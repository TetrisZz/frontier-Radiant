using System;
using System.Linq;
using Content.Client.UserInterface.Controls;
using Content.Client.VendingMachines.UI;
using Content.Shared.Clothing.Components;
using Content.Shared.Clothing.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.VendingMachines;
using Content.Shared.Preferences.Loadouts;
using Content.Shared.Cargo.Components;
using Robust.Client.GameObjects;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Sprite;

[TestFixture]
public sealed class LeisureCollectionTest
{
    [Test]
    public async Task ImportedStatesCategoriesAndRetractableHoodWork()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        await pair.Client.WaitAssertion(() =>
        {
            var client = pair.Client;
            var prototypes = client.ResolveDependency<IPrototypeManager>();
            var sprites = client.System<SpriteSystem>();
            var factory = client.ResolveDependency<IComponentFactory>();
            var count = 0;
            foreach (var prototype in prototypes.EnumeratePrototypes<EntityPrototype>())
            {
                if (!prototype.TryGetComponent<ClothingComponent>(out var clothing, factory)
                    || clothing!.RsiPath?.Contains("/Collection/", StringComparison.Ordinal) != true)
                    continue;

                var entity = client.EntMan.Spawn(prototype.ID);
                var sprite = client.EntMan.GetComponent<SpriteComponent>(entity);
                Assert.That(sprites.TryGetLayer((entity, sprite), 0, out var layer, false), Is.True, prototype.ID);
                var rsi = layer.ActualRsi;
                Assert.That(rsi, Is.Not.Null, prototype.ID);
                var slot = clothing.Slots switch
                {
                    SlotFlags.INNERCLOTHING => "INNERCLOTHING",
                    SlotFlags.OUTERCLOTHING => "OUTERCLOTHING",
                    SlotFlags.HEAD => "HELMET",
                    SlotFlags.UNDERWEARB => "UNDERWEARB",
                    SlotFlags.UNDERWEART => "UNDERWEART",
                    _ => throw new AssertionException($"Unexpected slot on {prototype.ID}: {clothing.Slots}"),
                };
                Assert.That(rsi!.TryGetState("equipped-" + slot, out _), Is.True, prototype.ID);
                client.EntMan.DeleteEntity(entity);
                count++;
            }
            Assert.That(count, Is.GreaterThanOrEqualTo(47));
            TestContext.Out.WriteLine($"Loaded icons and equipped states for {count} collection items.");

            var inventory = prototypes.Index<VendingMachineInventoryPrototype>("XomkaVendInventory");
            foreach (var pack in new[] { "XomkaVendInventory", "NudeVendInventory", "SexVendInventory" })
            {
                var catalogue = prototypes.Index<VendingMachineInventoryPrototype>(pack);
                Assert.That(catalogue.Categories, Is.Not.Empty, pack);
                Assert.That(catalogue.Categories.Values.SelectMany(items => items).Select(id => id.Id),
                    Is.EquivalentTo(catalogue.StartingInventory.Keys), pack);
            }
            var commonItems = prototypes.EnumeratePrototypes<LoadoutPrototype>()
                .Where(loadout => loadout.ID.StartsWith("Contractor", StringComparison.Ordinal))
                .SelectMany(loadout => loadout.Equipment.Values.Select(item => item.Id)).ToHashSet();
            foreach (var id in new[]
            {
                "ClothingUniformRadiantFittedTshirt", "ClothingUniformRadiantTankSwimsuit",
                "ClothingUniformRadiantVNeckBody", "ClothingUniformRadiantWhiteSwimsuit",
                "ClothingUniformRadiantBunnyBlack", "ClothingUniformRadiantBunnyBlue",
                "ClothingUniformRadiantBunnyOpen", "ClothingUniformRadiantBunnyRed",
                "ClothingUnderwearBottomRadiantStriped", "ClothingUnderwearBottomRadiantBee",
            })
                Assert.That(commonItems, Does.Not.Contain(id), id);
            foreach (var id in new[]
            {
                "ClothingUniformRadiantOpenMaidDress", "ClothingUniformRadiantLaceMaidDress",
                "ClothingUniformRadiantClassicMaidDress",
            })
            {
                var loadout = prototypes.Index<LoadoutPrototype>("Contractor" + id);
                Assert.That(loadout.GroupBy, Is.EqualTo("GorichnayaJumpsuits"), id);
                Assert.That(loadout.Price, Is.EqualTo(700), id);
                var entity = prototypes.Index<EntityPrototype>(id);
                Assert.That(entity.TryGetComponent<StaticPriceComponent>(out var price, factory), Is.True, id);
                Assert.That(price!.VendPrice, Is.EqualTo(700), id);
            }

            using var menu = new VendingMachineMenu();
            menu.SetInventoryCategories("XomkaVendInventory");
            Assert.That(menu.SetSize, Is.EqualTo(new System.Numerics.Vector2(500, 480)));
            var entries = new[]
            {
                "ClothingUniformRadiantWhiteSwimsuit",
                "ClothingOuterRadiantBathrobe",
                "ClothingUniformRadiantAsymmetricSkirt",
            }.Select(id => new VendingMachineInventoryEntry(InventoryType.Regular, id, 5)).ToList();
            menu.Populate(entries, true, 1, 100000, null);
            var list = menu.FindControl<SearchListContainer>("VendingContents");
            var visible = list.Data.Cast<VendorItemsListData>().ToArray();
            Assert.That(visible.Select(item => item.ItemProtoID.Id), Is.EquivalentTo(entries.Select(item => item.ID)));
            foreach (var item in visible)
                Assert.That(entries[item.ItemIndex].ID, Is.EqualTo(item.ItemProtoID.Id), "Display sorting must not change the purchased item.");

            var swimCategory = inventory.Categories.Keys.ToList().IndexOf("homkomat-category-swimwear") + 1;
            menu.SelectCategory(swimCategory);
            Assert.That(list.Data.Cast<VendorItemsListData>().Single().ItemProtoID.Id, Is.EqualTo(entries[0].ID));
            entries[0].Amount = 0;
            menu.UpdateAmounts(entries, 1, true);
            menu.SelectCategory(0);
            menu.SelectCategory(swimCategory);
            Assert.That(list.Data.Cast<VendorItemsListData>().Single().ItemText, Does.EndWith("[0]"),
                "Switching categories must retain the latest stock count.");
            var search = menu.FindControl<LineEdit>("SearchBar");
            search.SetText("no-such-item", invokeEvent: true);
            Assert.That(list.Data, Is.Empty);
            search.SetText(string.Empty, invokeEvent: true);
            Assert.That(list.Data, Has.Count.EqualTo(1));
            menu.SetInventoryCategories("AutoDrobeInventory");
            Assert.That(menu.FindControl<OptionButton>("CategorySelector").Visible, Is.False);
            TestContext.Out.WriteLine("Category filters, search, stock refresh and original purchase indices verified.");
        });

        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var inventory = entities.System<InventorySystem>();
            var user = entities.SpawnEntity("MobHuman", map.GridCoords);
            var suit = entities.SpawnEntity("ClothingOuterRadiantSharkSuit", map.GridCoords);
            var toggle = entities.GetComponent<ToggleableClothingComponent>(suit);
            Assert.That(toggle.ClothingUid, Is.Not.Null);
            Assert.That(toggle.Container!.ContainedEntity, Is.EqualTo(toggle.ClothingUid));
            Assert.That(inventory.TryEquip(user, suit, "outerClothing", force: true), Is.True);
            entities.System<ToggleableClothingSystem>().ToggleClothing(user, suit, toggle);
            Assert.That(inventory.TryGetSlotEntity(user, "head", out var hood), Is.True);
            Assert.That(hood, Is.EqualTo(toggle.ClothingUid));
            entities.System<ToggleableClothingSystem>().ToggleClothing(user, suit, toggle);
            Assert.That(inventory.TryGetSlotEntity(user, "head", out _), Is.False);
            Assert.That(toggle.Container.ContainedEntity, Is.EqualTo(hood));
            entities.DeleteEntity(user);
            TestContext.Out.WriteLine("Shark suit equips as outer clothing and deploys/retracts its own hood.");
        });
        await pair.CleanReturnAsync();
    }
}
