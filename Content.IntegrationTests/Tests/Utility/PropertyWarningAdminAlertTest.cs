using System;
using System.Collections.Generic;
using System.Linq;
using Content.Client._radiant.PropertyWarnings;
using Content.Client.UserInterface.Systems.Chat;
using Content.Server._radiant.PropertyWarnings;
using Content.Shared.Chat;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Tools.Components;
using Content.Shared.Wires;
using Robust.Client.UserInterface;
using Robust.Server.Player;
using Robust.Shared.GameObjects;
using Robust.Shared.Network;
using ServerWarnings = Content.Server._radiant.PropertyWarnings.PropertyWarningSystem;

namespace Content.IntegrationTests.Tests.Utility;

public sealed class PropertyWarningAdminAlertTest
{
    [Test]
    public async Task AdminReceivesEachActionOnceAndOnlyOneRepeatAfterAgreement()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings
            { Connected = true, Fresh = true, Destructive = true });
        try
        {
            var map = await pair.CreateTestMap();
            var otherMap = await pair.CreateTestMap();
            var em = pair.Server.EntMan;
            EntityUid user = default, target = default, tool = default, otherTarget = default;
            NetUserId playerId = default;
            const string firstPoint = "property-alert-A";
            const string secondPoint = "property-alert-B";
            await pair.Server.WaitAssertion(() =>
            {
                user = em.SpawnEntity("MobHuman", map.GridCoords);
                tool = em.SpawnEntity("Screwdriver", map.GridCoords);
                target = em.SpawnEntity("Airlock", map.GridCoords);
                otherTarget = em.SpawnEntity("Airlock", otherMap.GridCoords);
                var players = pair.Server.ResolveDependency<IPlayerManager>();
                var session = players.Sessions.Single();
                playerId = session.UserId;
                players.SetAttachedEntity(session, user);
                var marker = em.SpawnEntity("RadiantPropertyWarningMarker", map.GridCoords);
                em.GetComponent<PropertyWarningAreaComponent>(marker).PointName = firstPoint;
                var otherMarker = em.SpawnEntity("RadiantPropertyWarningMarker", otherMap.GridCoords);
                em.GetComponent<PropertyWarningAreaComponent>(otherMarker).PointName = secondPoint;
            });
            await pair.RunTicksSync(20);

            await ActMany(target);
            await CheckCount(firstPoint, 3);
            // Further actions before reading must not consume the post-agreement notification.
            await ActMany(target);
            await CheckCount(firstPoint, 3);
            await Agree();
            await pair.Server.WaitAssertion(() => Assert.That(em.System<ServerWarnings>()
                .HasAcknowledged(playerId, map.Grid.Owner), Is.True));
            await ActMany(target);
            await CheckCount(firstPoint, 6);
            await ActMany(target);
            await CheckCount(firstPoint, 6);

            // A different object on the same grid shares the limits.
            await pair.Server.WaitAssertion(() => target = em.SpawnEntity("Airlock", map.GridCoords));
            await ActMany(target);
            await CheckCount(firstPoint, 6);

            // Another protected point has its own action history.
            await pair.Server.WaitAssertion(() => Act(otherTarget, PropertyWarningAction.Damage));
            await CheckCount(secondPoint, 1);
            await Agree();
            // The first occurrence of a new action after agreement emits one alert, not two.
            await pair.Server.WaitAssertion(() => Act(otherTarget, PropertyWarningAction.Dismantle));
            await CheckCount(secondPoint, 2);
            await pair.Server.WaitAssertion(() =>
            {
                for (var i = 0; i < 20; i++)
                    Act(otherTarget, PropertyWarningAction.Dismantle);
            });
            await CheckCount(secondPoint, 3);

            async Task ActMany(EntityUid property)
            {
                await pair.Server.WaitAssertion(() =>
                {
                    foreach (var action in Enum.GetValues<PropertyWarningAction>())
                        for (var i = 0; i < 10; i++)
                            Act(property, action);
                });
            }

            void Act(EntityUid property, PropertyWarningAction action)
            {
                switch (action)
                {
                    case PropertyWarningAction.Damage:
                        em.System<DamageableSystem>().TryChangeDamage(property,
                            new DamageSpecifier(pair.Server.ProtoMan.Index<DamageTypePrototype>("Blunt"), 1), true, origin: user);
                        break;
                    case PropertyWarningAction.Dismantle:
                        em.EventBus.RaiseLocalEvent(property, new ToolUseAttemptEvent(user, 0, tool, ["Screwing"]));
                        break;
                    case PropertyWarningAction.Hack:
                        em.EventBus.RaiseLocalEvent(property, new WiresActionMessage(0, WiresAction.Pulse) { Actor = user });
                        break;
                }
            }

            async Task CheckCount(string point, int expected)
            {
                await pair.RunTicksSync(15);
                await pair.Client.WaitAssertion(() =>
                {
                    var controller = pair.Client.ResolveDependency<IUserInterfaceManager>().GetUIController<ChatUIController>();
                    var alerts = controller.History.Where(entry => entry.Msg.Channel == ChatChannel.AdminAlert
                        && entry.Msg.Message.Contains(point)).Select(entry => entry.Msg.Message).ToArray();
                    Assert.That(alerts, Has.Length.EqualTo(expected), point);
                    Assert.That(alerts.Distinct().Count(), Is.EqualTo(expected), "Alerts must distinguish actions and first/repeated attempts.");
                });
            }

            async Task Agree()
            {
                await pair.Client.WaitAssertion(() => Descendants(pair.Client.ResolveDependency<IUserInterfaceManager>().RootControl)
                    .OfType<PropertyWarningWindow>().Single().Confirm());
                await pair.RunTicksSync(15);
            }
        }
        finally { await pair.CleanReturnAsync(); }
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (var child in parent.Children)
        {
            yield return child;
            foreach (var nested in Descendants(child))
                yield return nested;
        }
    }
}
