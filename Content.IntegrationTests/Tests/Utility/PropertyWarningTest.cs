using System;
using System.Collections.Generic;
using System.Linq;
using Content.Client._radiant.PropertyWarnings;
using Content.Server._radiant.PropertyWarnings;
using Content.Shared.Construction.Components;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Emag.Systems;
using Content.Shared.Tools.Components;
using Content.Shared.Wires;
using Robust.Client.UserInterface;
using Robust.Server.Player;
using Robust.Shared.GameObjects;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;
using ServerWarnings = Content.Server._radiant.PropertyWarnings.PropertyWarningSystem;

namespace Content.IntegrationTests.Tests.Utility;

public sealed class PropertyWarningTest
{
    [Test]
    public async Task MarkerWarnsForPropertyActionsRequiresAgreementAndDoesNotBlockOrSpam()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings
            { Connected = true, Fresh = true, Destructive = true });
        try
        {
            var home = await pair.CreateTestMap();
            var em = pair.Server.EntMan;
            EntityUid user = default, tool = default;
            NetUserId playerId = default;
            await pair.Server.WaitAssertion(() =>
            {
                user = em.SpawnEntity("MobHuman", home.GridCoords);
                tool = em.SpawnEntity("Screwdriver", home.GridCoords);
                var players = pair.Server.ResolveDependency<IPlayerManager>();
                var session = players.Sessions.Single();
                playerId = session.UserId;
                players.SetAttachedEntity(session, user);
                var door = em.SpawnEntity("Airlock", home.GridCoords);
                Assert.That(em.System<ServerWarnings>().TryWarn(user, door), Is.False, "An unmarked grid must not warn.");
            });
            await pair.RunTicksSync(20);

            foreach (var action in new[] { "damage", "tool", "unanchor", "emag", "wire" })
            {
                var map = await pair.CreateTestMap();
                EntityUid property = default;
                await pair.Server.WaitAssertion(() =>
                {
                    property = em.SpawnEntity("Airlock", map.GridCoords);
                    var marker = em.SpawnEntity("RadiantPropertyWarningMarker", map.GridCoords);
                    var area = em.GetComponent<PropertyWarningAreaComponent>(marker);
                    area.Enabled = false;
                    Assert.That(em.System<ServerWarnings>().TryWarn(user, property), Is.False);
                    area.Enabled = true;
                    area.PointName = "Тестовая точка";
                    // Multiple markers share the same grid acknowledgement and cannot duplicate notices.
                    em.SpawnEntity("RadiantPropertyWarningMarker", map.GridCoords);
                    Assert.That(em.System<ServerWarnings>().TryWarn(user, user), Is.False, "Characters are not property.");
                    Assert.That(em.System<ServerWarnings>().TryWarn(user, property, ["Adjusting"]), Is.False);

                    switch (action)
                    {
                        case "damage":
                            var damage = em.GetComponent<DamageableComponent>(property);
                            var before = damage.TotalDamage;
                            em.System<DamageableSystem>().TryChangeDamage(property,
                                new DamageSpecifier(pair.Server.ProtoMan.Index<DamageTypePrototype>("Blunt"), 1),
                                true, origin: user);
                            Assert.That(damage.TotalDamage, Is.GreaterThan(before), "The warning must not cancel damage.");
                            break;
                        case "tool":
                            var attempt = new ToolUseAttemptEvent(user, 0, tool, ["Screwing"]);
                            em.EventBus.RaiseLocalEvent(property, attempt);
                            Assert.That(attempt.Cancelled, Is.False);
                            break;
                        case "unanchor":
                            var unanchor = new UnanchorAttemptEvent(user, tool);
                            em.EventBus.RaiseLocalEvent(property, unanchor);
                            Assert.That(unanchor.Cancelled, Is.False);
                            break;
                        case "emag":
                            var emag = new GotEmaggedEvent(user, EmagType.All);
                            em.EventBus.RaiseLocalEvent(property, ref emag);
                            break;
                        case "wire":
                            em.EventBus.RaiseLocalEvent(property, new WiresActionMessage(0, WiresAction.Cut) { Actor = user });
                            break;
                    }
                    Assert.That(em.System<ServerWarnings>().TryWarn(user, property), Is.False, "A pending notice must not spam.");
                });
                await pair.RunTicksSync(15);
                await pair.Client.WaitAssertion(() =>
                {
                    var windows = Descendants(pair.Client.ResolveDependency<IUserInterfaceManager>().RootControl)
                        .OfType<PropertyWarningWindow>().ToArray();
                    Assert.That(windows, Has.Length.EqualTo(1), action);
                    var window = windows.Single();
                    window.Close();
                    Assert.That(window.Parent, Is.Not.Null, "Closing without agreement must not dismiss the notice.");
                    window.Confirm();
                    Assert.That(window.Parent, Is.Null);
                });
                await pair.RunTicksSync(15);
                await pair.Server.WaitAssertion(() =>
                {
                    var system = em.System<ServerWarnings>();
                    Assert.That(system.HasAcknowledged(playerId, map.Grid.Owner), Is.True, action);
                    Assert.That(system.TryWarn(user, property), Is.False, "Agreement is remembered for this grid.");
                    Assert.That(system.HasAcknowledged(playerId, home.Grid.Owner), Is.False, "Agreement must not cover other grids.");
                });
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
