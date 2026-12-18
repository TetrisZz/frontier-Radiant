using Content.Shared.Storage.EntitySystems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Storage;

public sealed class RadiantTakeawayStorageTest
{
    [Test]
    public async Task BoxesAndBagsAcceptMealsButRejectOtherItems()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Fresh = true, Destructive = true });
        var map = await pair.CreateTestMap();

        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var storage = entities.System<SharedStorageSystem>();
            foreach (var prototype in new[] { "FoodLunchboxRadiantWhite", "FoodPaperBagRadiantFox" })
            {
                var container = entities.SpawnEntity(prototype, map.GridCoords);
                foreach (var rejectedPrototype in new[] { "Paper", "Pill", "ClothingHandsRadiantCommandantGloves" })
                {
                    var item = entities.SpawnEntity(rejectedPrototype, map.GridCoords);
                    Assert.That(storage.Insert(container, item, out _, playSound: false), Is.False, rejectedPrototype);
                }

                var meal = entities.SpawnEntity("FoodBurgerPlain", map.GridCoords);
                Assert.That(storage.Insert(container, meal, out _, playSound: false), Is.True, prototype);
                var dessert = entities.SpawnEntity("FoodRadiantStarCupcake", map.GridCoords);
                Assert.That(storage.Insert(container, dessert, out _, playSound: false), Is.True, prototype);
            }
        });

        await pair.CleanReturnAsync();
    }
}
