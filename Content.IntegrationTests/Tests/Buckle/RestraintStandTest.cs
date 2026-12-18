using Content.Shared._radiant;
using Content.Shared.ActionBlocker;
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.DetailExaminable;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Buckle;

public sealed class RestraintStandTest
{
    [Test]
    public async Task RopeStaysFittedUntilTheOccupantIsReleased()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Fresh = true, Destructive = true });
        try
        {
            var map = await pair.CreateTestMap();
            var entities = pair.Server.EntMan;
            var slots = entities.System<ItemSlotsSystem>();
            var buckle = entities.System<SharedBuckleSystem>();
            var blocker = entities.System<ActionBlockerSystem>();
            EntityUid stand = default, occupant = default, rope = default;
            const string ropeSlot = "restraint_rope";

            await pair.Server.WaitAssertion(() =>
            {
                stand = entities.SpawnEntity("RadiantShibariStand", map.GridCoords);
                occupant = entities.SpawnEntity("MobHuman", map.GridCoords);
                rope = entities.SpawnEntity("ClothingOuterShibari", map.GridCoords);
                var otherCuffs = entities.SpawnEntity("Handcuffs", map.GridCoords);

                Assert.That(buckle.TryBuckle(occupant, occupant, stand, popup: false), Is.False);
                Assert.That(slots.TryInsert(stand, ropeSlot, otherCuffs, null), Is.False);
                Assert.That(slots.TryInsert(stand, ropeSlot, rope, null), Is.True);
                Assert.That(buckle.TryBuckle(occupant, occupant, stand, popup: false), Is.True);
                Assert.That(blocker.CanUseHeldEntity(occupant, otherCuffs), Is.False);
                Assert.That(blocker.CanPickup(occupant, otherCuffs), Is.False);
                Assert.That(slots.TryEject(stand, ropeSlot, null, out _), Is.False);
            });

            await pair.RunTicksSync(20);
            await pair.Server.WaitAssertion(() =>
            {
                Assert.That(buckle.TryUnbuckle(occupant, occupant, popup: false), Is.False);
                Assert.That(entities.GetComponent<BuckleComponent>(occupant).Buckled, Is.True);
                Assert.That(slots.TryEject(stand, ropeSlot, null, out _), Is.False);
            });

            await pair.RunTicksSync(300);
            await pair.Server.WaitAssertion(() =>
            {
                Assert.That(entities.GetComponent<BuckleComponent>(occupant).Buckled, Is.False);
                Assert.That(blocker.CanInteract(occupant, stand), Is.True);
                Assert.That(slots.TryEject(stand, ropeSlot, null, out var removed), Is.True);
                Assert.That(removed, Is.EqualTo(rope));
            });
        }
        finally
        {
            await pair.CleanReturnAsync();
        }
    }

    [Test]
    public async Task XFrameRespectsRoleplaySettingsAndReleasesOnDeletion()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Fresh = true, Destructive = true });
        try
        {
            var map = await pair.CreateTestMap();
            await pair.Server.WaitAssertion(() =>
            {
                var entities = pair.Server.EntMan;
                var buckle = entities.System<SharedBuckleSystem>();
                var blocker = entities.System<ActionBlockerSystem>();
                var occupant = entities.SpawnEntity("MobHuman", map.GridCoords);
                var frame = entities.SpawnEntity("RadiantXFrame", map.GridCoords);
                var details = entities.EnsureComponent<DetailExaminableComponent>(occupant);

                details.ERPStatus = EnumERPStatus.NO;
                Assert.That(buckle.TryBuckle(occupant, occupant, frame, popup: false), Is.False);
                details.ERPStatus = EnumERPStatus.HALF;
                Assert.That(buckle.TryBuckle(occupant, occupant, frame, popup: false), Is.True);
                Assert.That(blocker.CanMove(occupant), Is.False);
                entities.DeleteEntity(frame);
                Assert.That(entities.GetComponent<BuckleComponent>(occupant).Buckled, Is.False);
                Assert.That(blocker.CanInteract(occupant, null), Is.True);
            });
        }
        finally
        {
            await pair.CleanReturnAsync();
        }
    }
}
