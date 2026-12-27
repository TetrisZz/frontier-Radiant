using System.Linq;
using Content.Server.Lathe;
using Content.Shared.Lathe;
using Content.Shared.Lathe.Prototypes;
using Content.Shared.VendingMachines;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Lathe;

public sealed class HomkomatUniformPrinterTest
{
    [Test]
    public async Task UniformPrinterOffersHomkomatClothingWithoutAccessories()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Fresh = true, Destructive = true });
        var map = await pair.CreateTestMap();

        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var prototypes = pair.Server.ProtoMan;
            var inventory = prototypes.Index<VendingMachineInventoryPrototype>("XomkaVendInventory");
            var expected = inventory.Categories
                .Where(category => category.Key != "homkomat-category-accessories")
                .SelectMany(category => category.Value)
                .Select(item => item.Id)
                .Where(id => id != "BoxRadiantMaidSet")
                .Append("ClothingUniformRadiantMaidDress")
                .Append("ClothingOuterRadiantMaidApron");

            var clothing = prototypes.Index<LatheRecipePackPrototype>("RadiantHomkomatClothing");
            Assert.That(clothing.Recipes.Select(id => prototypes.Index(id).Result?.Id), Is.EquivalentTo(expected));

            var printer = entities.SpawnEntity("UniformPrinter", map.GridCoords);
            var available = entities.System<LatheSystem>()
                .GetAvailableRecipes(printer, entities.GetComponent<LatheComponent>(printer));
            Assert.That(available, Is.SupersetOf(clothing.Recipes));
        });

        await pair.CleanReturnAsync();
    }
}
