using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Content.Client._radiant.PropertyWarnings;
using Content.Client.UserInterface.Systems.Chat;
using Content.Shared.Chat;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Projectiles;
using Content.Shared.Weapons.Ranged;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared._radiant.PropertyWarnings;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Server.Player;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;

namespace Content.IntegrationTests.Tests.Utility;

public sealed class PropertyWarningShootingTest
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task AccidentalHitsAndSinglePelletBurstsDoNotWarnButRepeatedShotsDo(bool hitscan)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Fresh = true, Destructive = true });
        try
        {
            var map = await pair.CreateTestMap();
            var em = pair.Server.EntMan;
            EntityUid user = default, target = default, gun = default;
            const string point = "property-shooting-test";
            await pair.Server.WaitAssertion(() =>
            {
                user = em.SpawnEntity("MobHumanDummy", map.GridCoords);
                target = em.SpawnEntity("Airlock", map.GridCoords);
                gun = em.SpawnEntity("NFWeaponPistolMk58", map.GridCoords);
                var marker = em.SpawnEntity("RadiantPropertyWarningMarker", map.GridCoords);
                em.GetComponent<Content.Server._radiant.PropertyWarnings.PropertyWarningAreaComponent>(marker).PointName = point;
                var players = pair.Server.ResolveDependency<IPlayerManager>();
                players.SetAttachedEntity(players.Sessions.Single(), user);
            });
            await pair.RunTicksSync(20);
            await pair.Server.WaitAssertion(() => Fire(12));
            await Check(0, 0); // Twelve pellets in one shot are still one accidental shot.
            await pair.RunTicksSync(11 * 60);
            await pair.Server.WaitAssertion(() => Fire(1));
            await Check(0, 0); // The old hit must expire, rather than count toward a later burst.
            await pair.Server.WaitAssertion(() => Fire(1));
            await Check(0, 0);
            await pair.Server.WaitAssertion(() => Fire(1));
            await Check(1, 1);
            await pair.Client.WaitAssertion(() => Windows().Single().Confirm());
            await pair.RunTicksSync(15);
            await pair.Server.WaitAssertion(() => { Fire(1); Fire(1); });
            await Check(0, 1); // Agreement requires a fresh series before reporting continued gunfire.
            await pair.Server.WaitAssertion(() => Fire(1));
            await Check(0, 2);
            await pair.Server.WaitAssertion(() => { for (var i = 0; i < 10; i++) Fire(1); });
            await Check(0, 2);

            void Fire(int pellets)
            {
                var damage = new DamageSpecifier(pair.Server.ProtoMan.Index<DamageTypePrototype>("Blunt"), 1);
                if (hitscan)
                {
                    var before = new SelfBeforeGunShotEvent(user, (gun, em.GetComponent<GunComponent>(gun)),
                        [(null, pair.Server.ProtoMan.Index<HitscanPrototype>("NFRedLightLaser"))]);
                    em.EventBus.RaiseLocalEvent(user, before);
                    for (var i = 0; i < pellets; i++)
                        em.System<DamageableSystem>().TryChangeDamage(target, damage, true, origin: user);
                    em.EventBus.RaiseLocalEvent(gun, new AmmoShotEvent { FiredProjectiles = new() });
                    return;
                }
                var projectiles = new List<EntityUid>();
                for (var i = 0; i < pellets; i++)
                    projectiles.Add(em.SpawnEntity("NFBulletPistol35", map.GridCoords.Offset(new Vector2(20, 20))));
                em.EventBus.RaiseLocalEvent(gun, new AmmoShotEvent { FiredProjectiles = projectiles });
                foreach (var projectile in projectiles)
                {
                    var hit = new ProjectileHitEvent(damage, target, user);
                    em.EventBus.RaiseLocalEvent(projectile, ref hit);
                    var health = em.GetComponent<DamageableComponent>(target);
                    var old = health.TotalDamage;
                    em.System<DamageableSystem>().TryChangeDamage(target, hit.Damage, true, origin: user);
                    Assert.That(health.TotalDamage, Is.GreaterThan(old), "Ignoring an accidental shot must not cancel its damage.");
                }
            }

            PropertyWarningWindow[] Windows() => Descendants(pair.Client.ResolveDependency<IUserInterfaceManager>().RootControl)
                .OfType<PropertyWarningWindow>().ToArray();

            async Task Check(int windows, int alerts)
            {
                await pair.RunTicksSync(15);
                await pair.Client.WaitAssertion(() =>
                {
                    Assert.That(Windows(), Has.Length.EqualTo(windows));
                    var controller = pair.Client.ResolveDependency<IUserInterfaceManager>().GetUIController<ChatUIController>();
                    Assert.That(controller.History.Count(entry => entry.Msg.Channel == ChatChannel.AdminAlert && entry.Msg.Message.Contains(point)),
                        Is.EqualTo(alerts));
                });
            }
        }
        finally { await pair.CleanReturnAsync(); }
    }

    [Test]
    public async Task WarningMessageExistsInBothLanguagesAndContainsTheFullRulesText()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Fresh = true, Destructive = true });
        try
        {
            await pair.Client.WaitAssertion(() =>
            {
                var loc = pair.Client.ResolveDependency<ILocalizationManager>();
                foreach (var language in new[] { "ru-RU", "en-US" })
                {
                    var culture = CultureInfo.GetCultureInfo(language);
                    if (!loc.HasCulture(culture))
                        loc.LoadCulture(culture);
                    loc.DefaultCulture = culture;
                    Assert.That(loc.TryGetString("property-warning-message", out var message), Is.True, language);
                    Assert.That(message, Does.StartWith("[bold]"));
                    Assert.That(message, Does.Contain(language == "ru-RU" ? "Согласен" : "I agree"), "The final paragraph must not be lost.");
                    Assert.That(message!.Length, Is.GreaterThan(500));
                    using var window = new PropertyWarningWindow(new PropertyWarningEvent(Guid.NewGuid(),
                        "property-warning-title", "property-warning-message", ""));
                    var label = Descendants(window).OfType<RichTextLabel>().Single(control => control.Name == "WarningText");
                    var formatted = label.GetFormattedMessage();
                    Assert.That(formatted, Is.Not.Null);
                    Assert.That(formatted!.ToString(), Does.Not.Contain("[bold]"));
                    Assert.That(formatted.ToString(), Does.Not.Contain("[/bold]"));
                    Assert.That(formatted.ToString(), Does.Contain(language == "ru-RU" ? "Согласен" : "I agree"));
                }
            });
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
