using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Content.Server.Chemistry.Components;
using Content.Server.Database;
using Content.Server.GameTicking;
using Content.Server._radiant.ResearchBlueprints;
using Content.Server._NF.Stacks.Components;
using Content.Shared._radiant.ResearchBlueprints;
using Content.Shared.Chemistry;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Destructible;
using Content.Shared.Examine;
using Content.Shared.GameTicking;
using Content.Shared.Research.Components;
using Content.Shared.UserInterface;
using Robust.Shared.Asynchronous;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown;
using YamlDotNet.RepresentationModel;

namespace Content.Server._radiant.Machines;

/// <summary>
/// Restore the round-start archive on spawn. Commit a normally ended round immediately before cleanup.
/// Destruction, server shutdown and aborted rounds never replace the last good archive.
/// </summary>
public sealed partial class PersistentMachineSystem : EntitySystem
{
    [Dependency] private IServerDbManager _db = default!;
    [Dependency] private ISerializationManager _serialization = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private ITaskManager _tasks = default!;
    [Dependency] private MetaDataSystem _metadata = default!;

    private readonly Dictionary<string, EntityUid> _claims = new();
    private readonly Dictionary<string, Task> _writes = new();
    private readonly Dictionary<string, Task<RadiantMachineStorage?>> _reads = new();
    private readonly Dictionary<string, (string Kind, string Payload)> _roundStart = new();
    private int _generation;
    private bool _roundEnded;

    public override void Initialize()
    {
        SubscribeLocalEvent<PersistentMachineComponent, MapInitEvent>(OnInit);
        SubscribeLocalEvent<PersistentMachineComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<PersistentMachineComponent, ActivatableUIOpenAttemptEvent>((uid, comp, args) =>
        { if (!comp.Available) args.Cancel(); });
        SubscribeLocalEvent<PersistentMachineComponent, ContainerIsInsertingAttemptEvent>((uid, comp, args) =>
        { if (IsInventoryContainer(uid, args.Container.ID) && !comp.Available && !comp.Restoring && !comp.Closing) args.Cancel(); });
        SubscribeLocalEvent<PersistentMachineComponent, ContainerIsRemovingAttemptEvent>((uid, comp, args) =>
        { if (IsInventoryContainer(uid, args.Container.ID) && !comp.Available && !comp.Restoring && !comp.Closing && !TerminatingOrDeleted(uid)) args.Cancel(); });
        SubscribeLocalEvent<PersistentMachineComponent, DestructionEventArgs>(OnDestroyed);
        SubscribeLocalEvent<PersistentMachineComponent, ExaminedEvent>((uid, comp, args) =>
            args.PushMarkup(Loc.GetString(comp.Failed ? "persistent-machine-error" : comp.Ready ? "persistent-machine-ready" : "persistent-machine-loading")));
        SubscribeLocalEvent<GameRunLevelChangedEvent>(OnRunLevelChanged);
        SubscribeLocalEvent<RoundRestartingEvent>(OnRoundRestarting);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestart);
    }

    private void OnInit(Entity<PersistentMachineComponent> ent, ref MapInitEvent args)
    {
        if (string.IsNullOrWhiteSpace(ent.Comp.StorageId) || ent.Comp.StorageId.Length > 128 ||
            _claims.TryGetValue(ent.Comp.StorageId, out var owner) && owner != ent.Owner && Exists(owner))
        {
            ent.Comp.Failed = true;
            Log.Warning($"Persistent machine {ToPrettyString(ent)} has an invalid or duplicate storage key '{ent.Comp.StorageId}'.");
            return;
        }
        ent.Comp.Kind = HasComp<BlueprintLibraryComponent>(ent) ? "blueprints" :
            HasComp<ChemMasterComponent>(ent) ? "chemicals" : HasComp<ContainerManagerComponent>(ent) ? "containers" : "";
        if (ent.Comp.Kind == "") { ent.Comp.Failed = true; return; }
        _claims[ent.Comp.StorageId] = ent;
        if (!_reads.TryGetValue(ent.Comp.StorageId, out var read))
        {
            _writes.TryGetValue(ent.Comp.StorageId, out var previous);
            _reads[ent.Comp.StorageId] = read = ReadRoundStart(ent.Comp.StorageId, previous);
        }
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ent.Comp.Loading = finished.Task;
        _ = Load(ent.Owner, ent.Comp.StorageId, read, _generation, finished);
    }

    private async Task<RadiantMachineStorage?> ReadRoundStart(string key, Task? previous)
    {
        // A new round may start before the previous round's SQL operation has completed.
        if (previous != null) await previous.ConfigureAwait(false);
        return await _db.GetMachineStorageAsync(key).ConfigureAwait(false);
    }

    private async Task Load(EntityUid uid, string key, Task<RadiantMachineStorage?> read, int generation, TaskCompletionSource finished)
    {
        try
        {
            var row = await read.ConfigureAwait(false);
            _tasks.RunOnMainThread(() =>
            {
                try
                {
                    if (generation != _generation || !TryComp<PersistentMachineComponent>(uid, out var comp) || comp.Closing || TerminatingOrDeleted(uid)) return;
                    if (!_roundStart.TryGetValue(key, out var start))
                    {
                        start = row == null ? (comp.Kind, Serialize(Capture(uid))) : (row.Kind, row.Payload);
                        _roundStart.Add(key, start);
                    }
                    if (start.Kind != comp.Kind) throw new InvalidDataException("The stored machine kind does not match this prototype.");
                    var yaml = new YamlStream();
                    using var reader = new StringReader(start.Payload);
                    yaml.Load(reader);
                    var snapshot = _serialization.Read<MachineStorageSnapshot>(yaml.Documents.Single().RootNode.ToDataNode(), notNullableOverride: true);
                    Restore((uid, comp), snapshot);
                    comp.LastPayload = start.Payload;
                    comp.Ready = true;
                    comp.Failed = false;
                    if (HasComp<BlueprintLibraryComponent>(uid))
                        EntityManager.System<BlueprintResearchSystem>().UpdateLibrary(uid);
                }
                catch (Exception error)
                {
                    if (TryComp<PersistentMachineComponent>(uid, out var comp)) comp.Failed = true;
                    Log.Error($"Failed restoring persistent machine '{key}': {error}");
                }
                finally { finished.TrySetResult(); }
            });
        }
        catch (Exception error)
        {
            _tasks.RunOnMainThread(() =>
            {
                if (generation == _generation && TryComp<PersistentMachineComponent>(uid, out var comp)) comp.Failed = true;
                Log.Error($"Failed reading persistent machine '{key}': {error}");
                finished.TrySetResult();
            });
        }
    }

    private IEnumerable<EntityUid> Blueprints(EntityUid uid)
        => TryComp<BlueprintReceiverComponent>(uid, out var receiver) && _containers.TryGetContainer(uid, receiver.ContainerId, out var container)
            ? container.ContainedEntities.Where(item => HasComp<BlueprintComponent>(item)).ToArray() : Array.Empty<EntityUid>();

    private bool IsInventoryContainer(EntityUid uid, string id)
        => TryComp<BlueprintReceiverComponent>(uid, out var receiver) && receiver.ContainerId == id ||
           HasComp<ChemMasterComponent>(uid) && id is SharedChemMaster.InputSlotName or SharedChemMaster.OutputSlotName ||
           TryComp<PersistentMachineComponent>(uid, out var persistence) && persistence.Kind == "containers";

    private MachineStorageSnapshot Capture(EntityUid uid)
    {
        if (Comp<PersistentMachineComponent>(uid).Kind == "containers") return CaptureContainers(uid);
        var snapshot = new MachineStorageSnapshot();
        foreach (var blueprint in Blueprints(uid))
        {
            var meta = MetaData(blueprint);
            snapshot.Blueprints.Add(new MachineStoredBlueprint
            {
                Prototype = meta.EntityPrototype?.ID ?? "ResearchRandomBlueprint",
                Name = Name(blueprint),
                Blueprint = _serialization.CreateCopy(Comp<BlueprintComponent>(blueprint), notNullableOverride: true),
            });
        }
        if (HasComp<ChemMasterComponent>(uid) && _solutions.TryGetSolution(uid, SharedChemMaster.BufferSolutionName, out _, out var solution))
            snapshot.Chemicals = solution.Clone();
        return snapshot;
    }

    private void Restore(Entity<PersistentMachineComponent> ent, MachineStorageSnapshot snapshot)
    {
        if (ent.Comp.Kind == "containers") { RestoreContainers(ent, snapshot); return; }
        if (snapshot.Version != 1) throw new InvalidDataException("Unsupported machine storage version.");
        foreach (var item in snapshot.Blueprints)
            if (!_prototypes.HasIndex<EntityPrototype>(item.Prototype)) throw new InvalidDataException($"Unknown stored blueprint prototype {item.Prototype}.");
        if (TryComp<ChemMasterComponent>(ent, out var chem))
            foreach (var id in snapshot.Chemicals.Contents.Select(reagent => reagent.Reagent.Prototype).Distinct())
                if (snapshot.Chemicals.GetTotalPrototypeQuantity(id) > chem.MaxReagentVolume)
                    throw new InvalidDataException($"Stored reagent {id} exceeds this machine's capacity.");

        ent.Comp.Restoring = true;
        try
        {
            foreach (var blueprint in Blueprints(ent).ToArray()) Del(blueprint);
            if (TryComp<BlueprintReceiverComponent>(ent, out var receiver))
            {
                var container = _containers.GetContainer(ent, receiver.ContainerId);
                foreach (var item in snapshot.Blueprints)
                {
                    var uid = EntityManager.CreateEntityUninitialized(item.Prototype, Transform(ent).Coordinates);
                    try
                    {
                        EntityManager.AddComponent(uid, _serialization.CreateCopy(item.Blueprint, notNullableOverride: true), overwrite: true);
                        // Older archives stored the rolled result alongside a random-paper prototype.
                        RemComp<RandomBlueprintComponent>(uid);
                        EntityManager.InitializeAndStartEntity(uid);
                        _metadata.SetEntityName(uid, item.Name);
                        if (!_containers.Insert(uid, container)) throw new InvalidDataException("Could not restore a stored blueprint into its machine.");
                    }
                    catch { if (Exists(uid)) Del(uid); throw; }
                }
            }
            if (chem != null && _solutions.TryGetSolution(ent.Owner, SharedChemMaster.BufferSolutionName, out var solution, out var buffer))
            {
                buffer.RemoveAllSolution();
                buffer.MaxVolume = Content.Shared.FixedPoint.FixedPoint2.MaxValue;
                buffer.CanReact = false;
                buffer.AddSolution(snapshot.Chemicals, _prototypes);
                _solutions.UpdateChemicals(solution.Value, needsReactionsProcessing: false);
            }
        }
        finally { ent.Comp.Restoring = false; }
    }

    private string Serialize(MachineStorageSnapshot snapshot)
    {
        using var writer = new StringWriter();
        // DataNode.Write preserves polymorphic !type tags, including DNA and disease data.
        _serialization.WriteValue(snapshot, alwaysWrite: true, notNullableOverride: true).Write(writer);
        return writer.ToString();
    }

    /// <summary>Wait for already captured restart writes; this cannot force a mid-round save.</summary>
    public Task WaitForWritesAsync() => Task.WhenAll(_writes.Values.ToArray());

    private void OnRunLevelChanged(GameRunLevelChangedEvent args)
    {
        if (args.Old != GameRunLevel.InRound || args.New != GameRunLevel.PostRound || _roundEnded) return;
        _roundEnded = true;
    }

    private void SaveArchives()
    {
        // Count ALL instances, including failed/duplicate machines. Never choose an arbitrary winner.
        var groups = new Dictionary<string, List<Entity<PersistentMachineComponent>>>();
        var query = EntityQueryEnumerator<PersistentMachineComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            if (TerminatingOrDeleted(uid) || comp.Closing) continue;
            if (!groups.TryGetValue(comp.StorageId, out var instances)) groups[comp.StorageId] = instances = new();
            instances.Add((uid, comp));
        }
        foreach (var (key, instances) in groups)
        {
            if (instances.Count != 1)
            {
                Log.Warning($"Not saving persistent archive '{key}': {instances.Count} instances exist.");
                continue;
            }
            var ent = instances[0];
            if (!ent.Comp.Available || ent.Comp.Restoring || _claims.GetValueOrDefault(key) != ent.Owner ||
                !_roundStart.TryGetValue(key, out var start) || start.Kind != ent.Comp.Kind) continue;
            try
            {
                var payload = Serialize(Capture(ent));
                _writes.TryGetValue(key, out var previous);
                _writes[key] = SaveAfter(previous, key, ent.Comp.Kind, payload);
            }
            catch (Exception error)
            {
                Log.Error($"Not saving persistent archive '{key}'; keeping the previous snapshot: {error}");
            }
        }
    }

    private async Task SaveAfter(Task? previous, string key, string kind, string payload)
    {
        try
        {
            if (previous != null) await previous.ConfigureAwait(false);
            await _db.SaveMachineStorageAsync(key, kind, payload).ConfigureAwait(false);
        }
        catch (Exception error) { Log.Error($"Failed saving persistent archive '{key}'; keeping the previous snapshot: {error}"); }
    }

    private void OnRoundRestart(RoundRestartCleanupEvent args)
    {
        _generation++;
        var query = EntityQueryEnumerator<PersistentMachineComponent>();
        while (query.MoveNext(out _, out var comp)) comp.Closing = true;
        _claims.Clear();
        _reads.Clear();
        _roundStart.Clear();
        _roundEnded = false;
    }

    private void OnRoundRestarting(RoundRestartingEvent args)
    {
        // Include post-round withdrawals/deposits, before any cleanup handler can remove items.
        if (!_roundEnded) return;
        _roundEnded = false;
        SaveArchives();
    }

    private void OnDestroyed(EntityUid uid, PersistentMachineComponent comp, DestructionEventArgs args)
    {
        // Damage and dropped contents must not erase the committed round-start backup.
        comp.Closing = true;
    }

    private void OnShutdown(Entity<PersistentMachineComponent> ent, ref ComponentShutdown args)
    {
        ent.Comp.Closing = true;
        if (_claims.GetValueOrDefault(ent.Comp.StorageId) == ent.Owner) _claims.Remove(ent.Comp.StorageId);
    }
}
