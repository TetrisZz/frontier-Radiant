using System.IO;
using System.Linq;
using System.Numerics;
using Content.Server._HL.Shipyard;
using Content.Server._Triad.Shipyard;
using Content.Server._radiant.ResearchBlueprints;
using Content.Shared._radiant.ResearchBlueprints;
using Content.Shared.Research.Components;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;

namespace Content.IntegrationTests.Tests.Storage;

public sealed class BlueprintPersistenceTest
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task LithographRetainsUniqueAndRandomBlueprintsAcrossRepeatedSaves(bool deposit)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Fresh = true, Destructive = true });
        try
        {
            var map = await pair.CreateTestMap();
            await pair.Server.WaitAssertion(() =>
            {
                var em = pair.Server.EntMan;
                var loader = em.System<MapLoaderSystem>();
                var containers = em.System<SharedContainerSystem>();
                var library = em.SpawnEntity("BlueprintLithograph", map.GridCoords);
                var grid = map.Grid.Owner;
                var container = containers.GetContainer(library, "blueprint");
                var legacy = em.SpawnEntity("NFBlueprintRogueSiliconSuperManipulator", map.GridCoords);
                Assert.That(containers.Insert(legacy, container), Is.True);
                foreach (var recipe in new[] { "PicoManipulatorStockPart", "JetpackCaptain" })
                {
                    var paper = em.SpawnEntity("ResearchRandomBlueprint", map.GridCoords);
                    em.System<BlueprintResearchSystem>().SetBlueprint((paper, em.GetComponent<BlueprintComponent>(paper)),
                        [recipe], new BlueprintModifiers { InstanceId = recipe, Lathe = "EngineeringTechFab" });
                    Assert.That(containers.Insert(paper, container), Is.True);
                }
                foreach (var prototype in new[]
                {
                    "NFBlueprintEngineeringRandom", "NFBlueprintSalvageRandom", "NFBlueprintScienceRandom",
                    "NFBlueprintServiceRandom", "NFBlueprintMedicalRandom", "NFBlueprintArsenalMercenaryRandom",
                })
                {
                    var paper = em.SpawnEntity(prototype, map.GridCoords);
                    Assert.That(em.GetComponent<BlueprintComponent>(paper).ProvidedRecipes, Has.Count.EqualTo(1));
                    Assert.That(containers.Insert(paper, container), Is.True);
                }
                var expectedBlueprints = container.ContainedEntities.SelectMany(entity =>
                {
                    var blueprint = em.GetComponent<BlueprintComponent>(entity);
                    return blueprint.ProvidedRecipes.Select(recipe => (recipe.Id, blueprint.Modifiers?.InstanceId));
                }).ToArray();
                var expectedCount = container.ContainedEntities.Count;
                for (var iteration = 0; iteration < 3; iteration++)
                {
                    string yaml;
                    if (deposit)
                    {
                        using var writer = new StringWriter();
                        Assert.That(loader.TrySaveEntity(library, writer), Is.True);
                        yaml = ShipSaveYamlSanitizer.ScrubStoredItemYaml(writer.ToString(), out _);
                    }
                    else
                    {
                        Assert.That(em.System<ShipyardGridSaveSystem>().TryBuildShipSaveYaml(grid, out yaml, out _), Is.True);
                    }
                    em.DeleteEntity(library);
                    // Reproduce an old save carrying both the already rolled recipes and a generator.
                    var root = (MappingDataNode)DataNodeParser.ParseYamlStream(new StringReader(yaml!)).Single().Root;
                    foreach (MappingDataNode group in root.Get<SequenceDataNode>("entities"))
                    {
                        if (group.Get<ValueDataNode>("proto").Value != "ResearchRandomBlueprint") continue;
                        foreach (MappingDataNode item in group.Get<SequenceDataNode>("entities"))
                        {
                            var components = item.Get<SequenceDataNode>("components");
                            components.Add(new MappingDataNode
                            {
                                { "type", "RandomBlueprint" }, { "blueprint", "NFEngineering" },
                                { "minRolls", "1" }, { "maxRolls", "1" },
                            });
                        }
                    }
                    using (var writer = new StringWriter())
                    {
                        root.Write(writer);
                        yaml = writer.ToString();
                    }
                    using var reader = new StringReader(yaml);
                    if (deposit)
                    {
                        Assert.That(loader.TryLoadEntity(reader, "blueprint deposit", out var loaded), Is.True);
                        library = loaded.Value.Owner;
                        em.System<SharedTransformSystem>().SetCoordinates(library, map.GridCoords);
                    }
                    else
                    {
                        Assert.That(loader.TryLoadGrid(map.MapId, reader, "blueprint ship", out var loaded,
                            offset: new Vector2(20 * (iteration + 1), 0)), Is.True);
                        library = em.EntityQuery<BlueprintLibraryComponent, TransformComponent>()
                            .Single(tuple => tuple.Item2.GridUid == loaded.Value.Owner).Item1.Owner;
                        grid = loaded.Value.Owner;
                    }
                    container = containers.GetContainer(library, "blueprint");
                    Assert.That(container.ContainedEntities, Has.Count.EqualTo(expectedCount));
                    Assert.That(container.ContainedEntities.SelectMany(entity =>
                    {
                        var blueprint = em.GetComponent<BlueprintComponent>(entity);
                        return blueprint.ProvidedRecipes.Select(recipe => (recipe.Id, blueprint.Modifiers?.InstanceId));
                    }), Is.EquivalentTo(expectedBlueprints));
                }
            });
        }
        finally { await pair.CleanReturnAsync(); }
    }
}
