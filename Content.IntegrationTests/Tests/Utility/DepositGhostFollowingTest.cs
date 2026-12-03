using System.IO;
using Content.Shared.Follower;
using Content.Shared.Follower.Components;
using Content.Shared.Storage;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Utility;

public sealed class DepositGhostFollowingTest
{
    [Test]
    public async Task SavingDepositContentsDoesNotInterruptUnrelatedGhosts()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Fresh = true, Destructive = true });
        try
        {
            var first = await pair.CreateTestMap();
            var second = await pair.CreateTestMap();
            await pair.Server.WaitAssertion(() =>
            {
                var em = pair.Server.EntMan;
                var followers = em.System<FollowerSystem>();
                var loader = em.System<MapLoaderSystem>();
                var person = em.SpawnEntity("MobHumanDummy", first.GridCoords);
                var anotherPerson = em.SpawnEntity("MobHumanDummy", first.GridCoords);
                var remotePerson = em.SpawnEntity("MobHumanDummy", second.GridCoords);
                var ghost = em.SpawnEntity("MobObserver", first.GridCoords);
                var anotherGhost = em.SpawnEntity("MobObserver", first.GridCoords);
                var remoteGhost = em.SpawnEntity("MobObserver", second.GridCoords);
                followers.StartFollowingEntity(ghost, person);
                followers.StartFollowingEntity(anotherGhost, anotherPerson);
                followers.StartFollowingEntity(remoteGhost, remotePerson);
                var bag = em.SpawnEntity("ClothingBackpack", first.GridCoords);
                var paper = em.SpawnEntity("Paper", first.GridCoords);
                var containers = em.System<SharedContainerSystem>();
                Assert.That(containers.Insert(paper, containers.GetContainer(bag, StorageComponent.ContainerId)), Is.True);

                // The deposit console invokes this exact loader path separately for each stored item.
                using (var writer = new StringWriter()) Assert.That(loader.TrySaveEntity(bag, writer), Is.True);
                Assert.That(em.GetComponent<FollowerComponent>(ghost).Following, Is.EqualTo(person));
                Assert.That(em.GetComponent<FollowerComponent>(anotherGhost).Following, Is.EqualTo(anotherPerson));
                Assert.That(em.GetComponent<FollowerComponent>(remoteGhost).Following, Is.EqualTo(remotePerson));

                var itemGhost = em.SpawnEntity("MobObserver", first.GridCoords);
                followers.StartFollowingEntity(itemGhost, paper);
                using (var writer = new StringWriter())
                {
                    Assert.That(loader.TrySaveEntity(bag, writer), Is.True);
                    Assert.That(writer.ToString(), Does.Not.Contain("MobObserver"), "Observers must not become part of stored inventory.");
                }
                Assert.That(em.HasComponent<FollowerComponent>(itemGhost), Is.False, "Only a follower of the saved hierarchy is detached.");
                Assert.That(em.EntityExists(itemGhost), Is.True);
                Assert.That(em.GetComponent<FollowerComponent>(ghost).Following, Is.EqualTo(person));
                Assert.That(em.GetComponent<FollowerComponent>(anotherGhost).Following, Is.EqualTo(anotherPerson));

                // Whole-grid saving must retain the original protection against dangling observer references.
                using (var writer = new StringWriter()) Assert.That(loader.TrySaveGrid(first.Grid, writer), Is.True);
                Assert.That(em.HasComponent<FollowerComponent>(ghost), Is.False);
                Assert.That(em.HasComponent<FollowerComponent>(anotherGhost), Is.False);
                Assert.That(em.GetComponent<FollowerComponent>(remoteGhost).Following, Is.EqualTo(remotePerson));
                Assert.That(em.EntityExists(ghost), Is.True);
                Assert.That(em.EntityExists(anotherGhost), Is.True);
            });
        }
        finally { await pair.CleanReturnAsync(); }
    }
}
