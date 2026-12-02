using System.IO;
using System.Linq;
using Content.Server._HL.Shipyard;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Components;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.IoC;

namespace Content.Server._radiant.Machines;

public sealed partial class PersistentMachineSystem
{
    [Dependency] private IDependencyCollection _dependencies = default!;
    [Dependency] private MapLoaderSystem _mapLoader = default!;

    private MachineStorageSnapshot CaptureContainers(EntityUid uid)
    {
        var snapshot = new MachineStorageSnapshot { Version = 2 };
        var containers = Comp<ContainerManagerComponent>(uid).Containers;
        var roots = containers.Values.SelectMany(container => container.ContainedEntities).ToHashSet();
        foreach (var id in containers.Keys) snapshot.Containers[id] = new();
        if (roots.Count == 0) return snapshot;

        var serializer = new EntitySerializer(_dependencies, SerializationOptions.Default with
        {
            MissingEntityBehaviour = MissingEntityBehaviour.Ignore,
            ErrorOnOrphan = false,
            LogAutoInclude = null,
        });
        serializer.SerializeEntityRecursive(roots);
        // Cancel the whole commit if any item would silently disappear from the archive.
        var expected = new HashSet<EntityUid>();
        foreach (var root in roots) AddContained(root, expected);
        if (expected.Any(item => !serializer.YamlUidMap.TryGetValue(item, out var id) || !serializer.EntityData.ContainsKey(id)))
            throw new InvalidDataException("Some inventory contents could not be serialized.");
        foreach (var (id, container) in containers)
            snapshot.Containers[id] = container.ContainedEntities.Select(item => serializer.YamlUidMap[item]).ToList();
        snapshot.EntityCount = serializer.EntityData.Count;
        using var writer = new StringWriter();
        serializer.Write().Write(writer);
        snapshot.Entities = ShipSaveYamlSanitizer.ScrubStoredItemYaml(writer.ToString(), out _);
        return snapshot;
    }

    private void AddContained(EntityUid uid, HashSet<EntityUid> entities)
    {
        if (!entities.Add(uid) || !TryComp<ContainerManagerComponent>(uid, out var manager)) return;
        foreach (var child in manager.Containers.Values.SelectMany(container => container.ContainedEntities))
            AddContained(child, entities);
    }

    private void RestoreContainers(Entity<PersistentMachineComponent> ent, MachineStorageSnapshot snapshot)
    {
        if (snapshot.Version != 2) throw new InvalidDataException("Unsupported container archive version.");
        var targets = Comp<ContainerManagerComponent>(ent).Containers;
        if (snapshot.Containers.Keys.Any(id => !targets.ContainsKey(id)))
            throw new InvalidDataException("This prototype no longer has a saved container.");
        var expectedRoots = snapshot.Containers.Values.SelectMany(ids => ids).ToArray();
        if (expectedRoots.Distinct().Count() != expectedRoots.Length)
            throw new InvalidDataException("An archived item occurs in multiple containers.");

        LoadResult? loaded = null;
        ent.Comp.Restoring = true;
        try
        {
            var items = new Dictionary<int, EntityUid>();
            if (snapshot.Entities != null)
            {
                // Use the same clock/action repair as deposits, without ship cargo filtering.
                using var reader = new StringReader(ShipSaveYamlSanitizer.ScrubStoredItemYaml(snapshot.Entities, out _));
                if (!_mapLoader.TryLoadGeneric(reader, "persistent container archive", out loaded,
                        new MapLoadOptions { DeserializationOptions = new DeserializationOptions { StoreYamlUids = true } }))
                    throw new InvalidDataException("Failed loading the inventory entity graph.");
                if (loaded.Maps.Count != 0 || loaded.Grids.Count != 0 || loaded.Entities.Count != snapshot.EntityCount ||
                    loaded.Entities.Any(item => !Exists(item)))
                    throw new InvalidDataException("Not all archived items could be restored.");
                foreach (var item in loaded.Entities)
                    if (TryComp<YamlUidComponent>(item, out var yaml)) items.Add(yaml.Uid, item);
                if (expectedRoots.Any(id => !items.ContainsKey(id)) ||
                    !loaded.RootNodes.SetEquals(expectedRoots.Select(id => items[id])))
                    throw new InvalidDataException("The archived root items do not match their containers.");
            }
            else if (snapshot.EntityCount != 0 || expectedRoots.Length != 0)
                throw new InvalidDataException("The inventory entity graph is missing.");

            foreach (var item in targets.Values.SelectMany(container => container.ContainedEntities).ToArray()) Del(item);
            foreach (var (id, ids) in snapshot.Containers)
                foreach (var item in ids)
                    if (!_containers.Insert(items[item], targets[id]) || !targets[id].Contains(items[item]))
                        throw new InvalidDataException("Could not insert an archived item into its container.");
            foreach (var item in items.Values) RemComp<YamlUidComponent>(item);
        }
        catch
        {
            if (loaded != null)
                foreach (var item in loaded.Entities)
                    if (Exists(item)) Del(item);
            throw;
        }
        finally { ent.Comp.Restoring = false; }
    }
}
