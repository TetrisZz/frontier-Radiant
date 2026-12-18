using System.Collections.Generic;
using System.Linq;
using Content.Server.Construction.Components;
using Content.Server.Lathe;
using Content.Shared._radiant.Skills;
using Content.Shared.Construction.Components;
using Content.Shared.EntityTable;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Lathe;
using Content.Shared.Materials;
using Content.Shared.Procedural.Loot;
using Content.Shared.VendingMachines;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Utility;

public sealed class AdultTechFabTest
{
    [Test]
    public async Task PrintsSexShopStockExceptKitsAndAppearsInExpeditionBonusLoot()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Fresh = true, Destructive = true });
        var map = await pair.CreateTestMap();

        await pair.Server.WaitAssertion(() =>
        {
            const string machineId = "RadiantAdultTechFab";
            const string boardId = "RadiantAdultTechFabCircuitboard";
            const string lootId = "RadiantAdultTechFabExpeditionLoot";
            var entities = pair.Server.EntMan;
            var prototypes = pair.Server.ResolveDependency<IPrototypeManager>();
            var machine = entities.SpawnEntity(machineId, map.GridCoords);
            var board = entities.SpawnEntity(boardId, map.GridCoords);
            Assert.That(entities.GetComponent<MachineComponent>(machine).Board?.Id, Is.EqualTo(boardId));
            Assert.That(entities.GetComponent<MachineBoardComponent>(board).Prototype.Id, Is.EqualTo(machineId));

            var lathe = entities.System<LatheSystem>();
            var recipes = lathe.GetAvailableRecipes(machine, entities.GetComponent<LatheComponent>(machine))
                .Select(id => prototypes.Index(id)).ToArray();
            var inventory = prototypes.Index<VendingMachineInventoryPrototype>("SexVendInventory");
            var kits = inventory.Categories["sexshop-category-kits"].Select(kit => kit.Id);
            var printableStock = inventory.StartingInventory.Keys.Except(kits);
            Assert.That(recipes.Select(recipe => recipe.Result?.Id), Is.EquivalentTo(printableStock));

            var standRecipe = recipes.Single(recipe => recipe.Result?.Id == "RadiantXFrameFlatpack");
            var storage = entities.System<SharedMaterialStorageSystem>();
            foreach (var (material, amount) in standRecipe.Materials)
                Assert.That(storage.TryChangeMaterialAmount(machine, material.Id, amount), Is.True, material.Id);
            Assert.That(lathe.TryAddToQueue(machine, standRecipe, 1), Is.True);

            foreach (var id in new[] { "NFSalvageLootModerate", "NFSalvageLootHazardous", "NFSalvageLootExtreme" })
                Assert.That(prototypes.Index<SalvageLootPrototype>(id).BonusLoot?.Id, Is.EqualTo("RadiantExpeditionBonusLoot"));

            var loot = prototypes.Index<EntityTablePrototype>(lootId);
            Assert.That(loot.Table.Prob, Is.EqualTo(0.05));
            var tables = entities.System<EntityTableSystem>();
            var random = new Random(223);
            var outcomes = new HashSet<string>();
            for (var roll = 0; roll < 500; roll++)
            {
                var drops = tables.GetSpawns(loot, random).ToArray();
                Assert.That(drops.Length, Is.LessThanOrEqualTo(1));
                if (drops.Length == 1)
                    outcomes.Add(drops[0].Id);
            }
            Assert.That(outcomes, Is.EquivalentTo(new[] { boardId, machineId }));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ExpeditionVendorsCanBeUnanchoredWithWrench()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Fresh = true, Destructive = true });
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        var vendorIds = new[] { "VendingMachineHomka", "VendingMachineRadiant", "SexVendingMachineRadiant" };
        var user = EntityUid.Invalid;
        var wrench = EntityUid.Invalid;

        await pair.Server.WaitAssertion(() =>
        {
            var prototypes = pair.Server.ResolveDependency<IPrototypeManager>();
            var loot = prototypes.Index<EntityTablePrototype>("RadiantExpeditionBonusLoot");
            var vendingLoot = prototypes.Index<EntityTablePrototype>("RadiantVendingExpeditionLoot");
            Assert.That(vendingLoot.Table.Prob, Is.EqualTo(0.05));
            var tables = entities.System<EntityTableSystem>();
            var random = new Random(728);
            var vendorsSeen = new HashSet<string>();
            for (var roll = 0; roll < 1000; roll++)
            {
                var vendors = tables.GetSpawns(loot, random).Select(drop => drop.Id).Intersect(vendorIds).ToArray();
                Assert.That(vendors.Length, Is.LessThanOrEqualTo(1));
                vendorsSeen.UnionWith(vendors);
            }
            Assert.That(vendorsSeen, Is.EquivalentTo(vendorIds));

            user = entities.SpawnEntity("MobHuman", map.GridCoords);
            wrench = entities.SpawnEntity("Wrench", map.GridCoords);
            var skills = entities.EnsureComponent<ProfessionalSkillsComponent>(user);
            skills.Levels[(int) ProfessionalSkill.Engineering] = 3;
            Assert.That(entities.System<SharedHandsSystem>().TryPickup(user, wrench), Is.True);
        });

        foreach (var id in vendorIds)
        {
            var vendor = EntityUid.Invalid;
            await pair.Server.WaitAssertion(() =>
            {
                vendor = entities.SpawnEntity(id, map.GridCoords);
                Assert.That(entities.GetComponent<TransformComponent>(vendor).Anchored, Is.True, id);
                var interaction = new InteractUsingEvent(user, wrench, vendor, map.GridCoords);
                entities.EventBus.RaiseLocalEvent(vendor, interaction);
                Assert.That(interaction.Handled, Is.True, id);
            });

            await pair.RunTicksSync(180);
            await pair.Server.WaitAssertion(() =>
            {
                Assert.That(entities.GetComponent<TransformComponent>(vendor).Anchored, Is.False, id);
                entities.DeleteEntity(vendor);
            });
        }

        await pair.CleanReturnAsync();
    }
}
