using System.Collections.Generic;
using System.IO;
using System.Linq;
using Content.IntegrationTests.Pair;
using Content.Server.Database;
using Content.Server.GameTicking;
using Content.Server._radiant.Machines;
using Content.Server._radiant.ResearchBlueprints;
using Content.Shared._radiant.ResearchBlueprints;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.Chemistry;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Destructible;
using Content.Shared.FixedPoint;
using Content.Shared.GameTicking;
using Content.Shared.Lock;
using Content.Shared.Paper;
using Content.Shared.Research.Components;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests.Utility;

public sealed class PersistentArchiveRoundTest
{
    // Literal old-format payloads: no v2 inventory fields, and no migration/rewriting on load.
    private const string LegacyChemicals = """
        version: 1
        blueprints: []
        chemicals:
          reagents:
          - ReagentId: Water
            Quantity: 17
          canReact: false
        """;

    private const string LegacyBlueprints = """
        version: 1
        blueprints:
        - prototype: NFBlueprintEngineeringRandom
          name: legacy captain jetpack
          blueprint:
            providedRecipes: [JetpackCaptain]
            randomizeModifiers: false
        chemicals:
          reagents: []
        """;

    [Test]
    public async Task LegacyArchivesSurviveGriefRespawnAbortedRoundAndNormalCommit()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Fresh = true, Destructive = true });
        try
        {
            var map = await pair.CreateTestMap();
            var em = pair.Server.EntMan;
            var database = pair.Server.ResolveDependency<IServerDbManager>();
            var chemKey = "legacy-chem-" + Guid.NewGuid().ToString("N");
            var libraryKey = "legacy-library-" + Guid.NewGuid().ToString("N");
            await database.SaveMachineStorageAsync(chemKey, "chemicals", LegacyChemicals);
            await database.SaveMachineStorageAsync(libraryKey, "blueprints", LegacyBlueprints);
            EntityUid chem = default, library = default;
            await pair.Server.WaitAssertion(() =>
            {
                chem = Spawn(em, "ChemMasterPhoenixPersistent", chemKey, map.GridCoords);
                library = Spawn(em, "BlueprintLithographAcorpPersistent", libraryKey, map.GridCoords);
            });
            await Loaded(pair, chem, library);
            await pair.Server.WaitAssertion(() =>
            {
                Assert.That(BufferAmount(em, chem), Is.EqualTo(FixedPoint2.New(17)));
                var paper = Contents(em, library, "blueprint").Single();
                Assert.That(em.GetComponent<BlueprintComponent>(paper).ProvidedRecipes.Select(id => id.Id), Is.EquivalentTo(new[] { "JetpackCaptain" }));
                Assert.That(em.GetComponent<MetaDataComponent>(paper).EntityName, Is.EqualTo("legacy captain jetpack"));
                SetWater(em, chem, 99);
                em.DeleteEntity(paper);
            });
            await pair.RunTicksSync(3);
            Assert.That((await database.GetMachineStorageAsync(chemKey))!.Payload, Is.EqualTo(LegacyChemicals));
            Assert.That((await database.GetMachineStorageAsync(libraryKey))!.Revision, Is.EqualTo(1));

            await pair.Server.WaitAssertion(() =>
            {
                em.EventBus.RaiseLocalEvent(chem, new DestructionEventArgs());
                em.EventBus.RaiseLocalEvent(library, new DestructionEventArgs());
                em.DeleteEntity(chem);
                em.DeleteEntity(library);
                chem = Spawn(em, "ChemMasterPhoenixPersistent", chemKey, map.GridCoords);
                library = Spawn(em, "BlueprintLithographAcorpPersistent", libraryKey, map.GridCoords);
            });
            await Loaded(pair, chem, library);
            await pair.Server.WaitAssertion(() =>
            {
                Assert.That(BufferAmount(em, chem), Is.EqualTo(FixedPoint2.New(17)), "Respawn restores the start-of-round snapshot.");
                Assert.That(Contents(em, library, "blueprint"), Has.Count.EqualTo(1));
                SetWater(em, chem, 88);
                em.EventBus.RaiseEvent(EventSource.Local, new RoundRestartCleanupEvent());
                em.DeleteEntity(chem);
                em.DeleteEntity(library);
                chem = Spawn(em, "ChemMasterPhoenixPersistent", chemKey, map.GridCoords);
                library = Spawn(em, "BlueprintLithographAcorpPersistent", libraryKey, map.GridCoords);
            });
            await Loaded(pair, chem, library);
            Assert.That((await database.GetMachineStorageAsync(chemKey))!.Revision, Is.EqualTo(1), "Cleanup without a normal round end must not write.");

            await pair.Server.WaitAssertion(() =>
            {
                Assert.That(BufferAmount(em, chem), Is.EqualTo(FixedPoint2.New(17)));
                SetWater(em, chem, 42);
                EndRound(em);
                // Changes made after the scoreboard must be captured at restart, not duplicated.
                SetWater(em, chem, 1);
                em.DeleteEntity(Contents(em, library, "blueprint").Single());
            });
            await Flush(pair);
            Assert.That((await database.GetMachineStorageAsync(chemKey))!.Revision, Is.EqualTo(1), "The scoreboard must not commit an inventory players can still change.");
            await pair.Server.WaitAssertion(() =>
            {
                em.EventBus.RaiseEvent(EventSource.Local, new RoundRestartingEvent());
                em.EventBus.RaiseEvent(EventSource.Local, new RoundRestartCleanupEvent());
                em.DeleteEntity(chem);
                em.DeleteEntity(library);
                chem = Spawn(em, "ChemMasterPhoenixPersistent", chemKey, map.GridCoords);
                library = Spawn(em, "BlueprintLithographAcorpPersistent", libraryKey, map.GridCoords);
            });
            await Loaded(pair, chem, library);
            await pair.Server.WaitAssertion(() =>
            {
                Assert.That(BufferAmount(em, chem), Is.EqualTo(FixedPoint2.New(1)));
                Assert.That(Contents(em, library, "blueprint"), Is.Empty);
            });
            Assert.That((await database.GetMachineStorageAsync(chemKey))!.Revision, Is.EqualTo(2));
        }
        finally { await pair.CleanReturnAsync(); }
    }

    [Test]
    public async Task MissingAndDuplicateIdsKeepTheirPreviousDatabaseRows()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Fresh = true, Destructive = true });
        try
        {
            var map = await pair.CreateTestMap();
            var em = pair.Server.EntMan;
            var database = pair.Server.ResolveDependency<IServerDbManager>();
            foreach (var count in new[] { 0, 2, 3 })
            {
                var key = "ambiguous-" + Guid.NewGuid().ToString("N");
                await database.SaveMachineStorageAsync(key, "chemicals", LegacyChemicals);
                var machines = new List<EntityUid>();
                await pair.Server.WaitAssertion(() => machines.Add(Spawn(em, "ChemMasterPhoenixPersistent", key, map.GridCoords)));
                await Loaded(pair, machines[0]);
                await pair.Server.WaitAssertion(() =>
                {
                    SetWater(em, machines[0], 999);
                    if (count == 0) em.DeleteEntity(machines[0]);
                    for (var i = 1; i < count; i++)
                    {
                        var duplicate = Spawn(em, "ChemMasterPhoenixPersistent", key, map.GridCoords);
                        machines.Add(duplicate);
                        Assert.That(em.GetComponent<PersistentMachineComponent>(duplicate).Available, Is.False);
                    }
                    EndRound(em);
                    em.EventBus.RaiseEvent(EventSource.Local, new RoundRestartingEvent());
                    em.EventBus.RaiseEvent(EventSource.Local, new RoundRestartCleanupEvent());
                });
                await Flush(pair);
                var row = await database.GetMachineStorageAsync(key);
                Assert.That(row!.Payload, Is.EqualTo(LegacyChemicals), $"{count} instances must not overwrite the archive.");
                Assert.That(row.Revision, Is.EqualTo(1));
                await pair.Server.WaitAssertion(() =>
                {
                    em.EventBus.RaiseEvent(EventSource.Local, new RoundRestartCleanupEvent());
                    foreach (var machine in machines) if (em.EntityExists(machine)) em.DeleteEntity(machine);
                });
            }
        }
        finally { await pair.CleanReturnAsync(); }
    }

    [Test]
    public async Task DvbArchivesRestoreNestedInventoriesAndHaveIndependentKeysAndAccess()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Fresh = true, Destructive = true });
        try
        {
            var map = await pair.CreateTestMap();
            var em = pair.Server.EntMan;
            var highKey = "high-" + Guid.NewGuid().ToString("N");
            var mediumKey = "medium-" + Guid.NewGuid().ToString("N");
            EntityUid high = default, medium = default;
            await pair.Server.WaitAssertion(() =>
            {
                high = Spawn(em, "RadiantDvbArchiveHigh", highKey, map.GridCoords);
                medium = Spawn(em, "RadiantDvbArchiveMedium", mediumKey, map.GridCoords);
            });
            await Loaded(pair, high, medium);
            await pair.Server.WaitAssertion(() =>
            {
                Assert.That(em.GetComponent<LockComponent>(high).Locked, Is.True);
                Assert.That(em.GetComponent<LockComponent>(medium).Locked, Is.True);
                var sheriff = em.SpawnEntity(null, map.GridCoords);
                var bailiff = em.SpawnEntity(null, map.GridCoords);
                em.AddComponent<AccessComponent>(sheriff);
                em.AddComponent<AccessComponent>(bailiff);
                Assert.That(em.System<SharedAccessSystem>().TrySetTags(sheriff, ["HeadOfSecurity"]), Is.True);
                Assert.That(em.System<SharedAccessSystem>().TrySetTags(bailiff, ["Bailiff"]), Is.True);
                var access = em.System<AccessReaderSystem>();
                Assert.That(access.IsAllowed(sheriff, high), Is.True);
                Assert.That(access.IsAllowed(bailiff, high), Is.False);
                Assert.That(access.IsAllowed(sheriff, medium), Is.True);
                Assert.That(access.IsAllowed(bailiff, medium), Is.True);
                Assert.That(em.GetComponent<StorageComponent>(high).Grid, Is.EqualTo(em.GetComponent<StorageComponent>(medium).Grid));

                var bag = em.SpawnEntity("ClothingBackpack", map.GridCoords);
                var box = em.SpawnEntity("BoxCardboard", map.GridCoords);
                var paper = em.SpawnEntity("Paper", map.GridCoords);
                em.GetComponent<PaperComponent>(paper).Content = "permanent evidence";
                em.System<MetaDataSystem>().SetEntityName(bag, "marked evidence bag");
                var blueprint = em.SpawnEntity("ResearchRandomBlueprint", map.GridCoords);
                em.System<BlueprintResearchSystem>().SetBlueprint((blueprint, em.GetComponent<BlueprintComponent>(blueprint)),
                    ["JetpackCaptain"], new BlueprintModifiers { InstanceId = "nested-archive-blueprint", TimeMultiplier = 3, MaterialMultiplier = 2 });
                Insert(high, bag);
                Insert(bag, box);
                Insert(box, paper);
                Insert(bag, blueprint);
                var loose = em.SpawnEntity("Paper", map.GridCoords);
                em.GetComponent<PaperComponent>(loose).Content = "loose inventory record";
                Insert(high, loose);
                var bagLocation = new ItemStorageLocation(Angle.FromDegrees(180), new Vector2i(6, 2));
                Assert.That(em.System<SharedStorageSystem>().TrySetItemStorageLocation((bag, null), (high, null), bagLocation), Is.True);
                Assert.That(em.System<SharedStorageSystem>().TrySetItemStorageLocation((loose, null), (high, null),
                    new ItemStorageLocation(Angle.FromDegrees(90), new Vector2i(4, 0))), Is.True);
                // These prototypes deliberately forbid map saving; only those items should be skipped.
                Insert(high, em.SpawnEntity("NFBlueprintEngineeringRandom", map.GridCoords));
                Insert(bag, em.SpawnEntity("NFBlueprintScienceRandom", map.GridCoords));
                Insert(bag, em.SpawnEntity("NFBlueprintEngineeringRandom", map.GridCoords));
                Insert(medium, em.SpawnEntity("Wrench", map.GridCoords));
                EndRound(em);
                em.EventBus.RaiseEvent(EventSource.Local, new RoundRestartingEvent());
                em.EventBus.RaiseEvent(EventSource.Local, new RoundRestartCleanupEvent());
            });
            await Flush(pair);
            var database = pair.Server.ResolveDependency<IServerDbManager>();
            Assert.That((await database.GetMachineStorageAsync(highKey))!.Kind, Is.EqualTo("containers"));
            Assert.That((await database.GetMachineStorageAsync(mediumKey))!.Payload, Does.Not.Contain("permanent evidence"));

            await pair.Server.WaitAssertion(() =>
            {
                em.EventBus.RaiseEvent(EventSource.Local, new RoundRestartCleanupEvent());
                em.DeleteEntity(high);
                em.DeleteEntity(medium);
                high = Spawn(em, "RadiantDvbArchiveHigh", highKey, map.GridCoords);
                medium = Spawn(em, "RadiantDvbArchiveMedium", mediumKey, map.GridCoords);
            });
            await Loaded(pair, high, medium);
            await pair.Server.WaitAssertion(() =>
            {
                var roots = Contents(em, high, StorageComponent.ContainerId);
                Assert.That(roots, Has.Count.EqualTo(2));
                Assert.That(em.GetComponent<PaperComponent>(roots.Single(item => em.HasComponent<PaperComponent>(item))).Content, Is.EqualTo("loose inventory record"));
                var bag = roots.Single(item => em.HasComponent<StorageComponent>(item));
                Assert.That(em.GetComponent<StorageComponent>(high).StoredItems[bag],
                    Is.EqualTo(new ItemStorageLocation(Angle.FromDegrees(180), new Vector2i(6, 2))));
                var loose = roots.Single(item => em.HasComponent<PaperComponent>(item));
                Assert.That(em.GetComponent<StorageComponent>(high).StoredItems[loose],
                    Is.EqualTo(new ItemStorageLocation(Angle.FromDegrees(90), new Vector2i(4, 0))));
                Assert.That(em.GetComponent<MetaDataComponent>(bag).EntityName, Is.EqualTo("marked evidence bag"));
                var bagItems = Contents(em, bag, StorageComponent.ContainerId);
                Assert.That(bagItems, Has.Count.EqualTo(2));
                var box = bagItems.Single(item => em.HasComponent<StorageComponent>(item));
                var items = Contents(em, box, StorageComponent.ContainerId);
                Assert.That(items, Has.Count.EqualTo(1));
                Assert.That(em.GetComponent<PaperComponent>(items.Single(item => em.HasComponent<PaperComponent>(item))).Content, Is.EqualTo("permanent evidence"));
                var blueprint = em.GetComponent<BlueprintComponent>(bagItems.Single(item => em.HasComponent<BlueprintComponent>(item)));
                Assert.That(blueprint.Modifiers!.InstanceId, Is.EqualTo("nested-archive-blueprint"));
                Assert.That(blueprint.Modifiers.TimeMultiplier, Is.EqualTo(3));
                Assert.That(blueprint.ProvidedRecipes.Select(id => id.Id), Is.EquivalentTo(new[] { "JetpackCaptain" }));
                Assert.That(em.GetComponent<MetaDataComponent>(Contents(em, medium, StorageComponent.ContainerId).Single()).EntityPrototype!.ID, Is.EqualTo("Wrench"));
                // Mid-round loss can be rolled back by respawning the same prototype.
                em.DeleteEntity(bag);
                em.DeleteEntity(high);
                high = Spawn(em, "RadiantDvbArchiveHigh", highKey, map.GridCoords);
            });
            await Loaded(pair, high);
            await pair.Server.WaitAssertion(() => Assert.That(Contents(em, high, StorageComponent.ContainerId), Has.Count.EqualTo(2)));

            void Insert(EntityUid container, EntityUid item)
                => Assert.That(em.System<SharedContainerSystem>().Insert(item, em.System<SharedContainerSystem>().GetContainer(container, StorageComponent.ContainerId)), Is.True);
        }
        finally { await pair.CleanReturnAsync(); }
    }

    private static EntityUid Spawn(IEntityManager em, string prototype, string key, EntityCoordinates coordinates)
    {
        var uid = em.CreateEntityUninitialized(prototype, coordinates);
        em.GetComponent<PersistentMachineComponent>(uid).StorageId = key;
        em.InitializeAndStartEntity(uid);
        return uid;
    }

    private static List<EntityUid> Contents(IEntityManager em, EntityUid uid, string container)
        => em.System<SharedContainerSystem>().GetContainer(uid, container).ContainedEntities.ToList();

    private static FixedPoint2 BufferAmount(IEntityManager em, EntityUid uid)
    {
        Assert.That(em.System<SharedSolutionContainerSystem>().TryGetSolution(uid, SharedChemMaster.BufferSolutionName, out _, out var buffer), Is.True);
        return buffer!.GetTotalPrototypeQuantity("Water");
    }

    private static void SetWater(IEntityManager em, EntityUid uid, int amount)
    {
        var solutions = em.System<SharedSolutionContainerSystem>();
        Assert.That(solutions.TryGetSolution(uid, SharedChemMaster.BufferSolutionName, out var solution, out var buffer), Is.True);
        buffer!.RemoveAllSolution();
        Assert.That(solutions.TryAddReagent(solution!.Value, "Water", amount), Is.True);
    }

    private static void EndRound(IEntityManager em)
        => em.EventBus.RaiseEvent(EventSource.Local, new GameRunLevelChangedEvent(GameRunLevel.InRound, GameRunLevel.PostRound));

    private static async Task Flush(TestPair pair)
    {
        var task = Task.CompletedTask;
        await pair.Server.WaitAssertion(() => task = pair.Server.EntMan.System<PersistentMachineSystem>().WaitForWritesAsync());
        await task;
    }

    private static async Task Loaded(TestPair pair, params EntityUid[] entities)
    {
        for (var i = 0; i < 250; i++)
        {
            var ready = false;
            await pair.Server.WaitAssertion(() =>
            {
                var components = entities.Select(uid => pair.Server.EntMan.GetComponent<PersistentMachineComponent>(uid)).ToArray();
                Assert.That(components.All(comp => !comp.Failed), Is.True, "Archive hydration failed.");
                ready = components.All(comp => comp.Ready);
            });
            if (ready) return;
            await pair.RunTicksSync(1);
            await Task.Delay(10);
        }
        Assert.Fail("Archive did not finish loading.");
    }
}
