using System.Linq;
using Content.Server.Administration.Logs;
using Content.Server.Chat.Managers;
using Content.Shared._radiant.PropertyWarnings;
using Content.Shared.Body.Components;
using Content.Shared.Construction.Components;
using Content.Shared.Damage;
using Content.Shared.Database;
using Content.Shared.Doors.Components;
using Content.Shared.Emag.Systems;
using Content.Shared.GameTicking;
using Content.Shared.Mobs.Components;
using Content.Shared.Projectiles;
using Content.Shared.Storage.Components;
using Content.Shared.Tools.Components;
using Content.Shared.Wall;
using Content.Shared.Wires;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged;
using Robust.Server.Player;
using Robust.Shared.Containers;
using Robust.Shared.Enums;
using Robust.Shared.Network;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._radiant.PropertyWarnings;

public sealed class PropertyWarningSystem : EntitySystem
{
    [Dependency] private readonly IPlayerManager _players = default!;
    [Dependency] private readonly SharedContainerSystem _containers = default!;
    [Dependency] private readonly IChatManager _chat = default!;
    [Dependency] private readonly IAdminLogManager _adminLogs = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly IGameTiming _timing = default!;

    private readonly HashSet<(NetUserId Player, EntityUid Grid)> _acknowledged = new();
    private readonly Dictionary<(NetUserId Player, EntityUid Grid), Guid> _pending = new();
    private readonly HashSet<(NetUserId Player, EntityUid Grid, PropertyWarningAction Action)> _alerted = new();
    private readonly HashSet<(NetUserId Player, EntityUid Grid, PropertyWarningAction Action)> _repeated = new();
    private readonly Dictionary<(EntityUid User, EntityUid Target), GameTick> _projectileDamage = new();
    private readonly Dictionary<(NetUserId Player, EntityUid Grid), ShotWindow> _shotWindows = new();
    private readonly Dictionary<EntityUid, (EntityUid Gun, GameTick Tick, Guid Id)> _hitscanShots = new();

    private sealed class ShotWindow
    {
        public readonly List<(Guid Id, TimeSpan Time)> Hits = new();
        public TimeSpan Expires;
    }

    public override void Initialize()
    {
        SubscribeLocalEvent<TransformComponent, BeforeDamageChangedEvent>(OnDamage);
        SubscribeLocalEvent<TransformComponent, ToolUseAttemptEvent>(OnTool);
        SubscribeLocalEvent<TransformComponent, UnanchorAttemptEvent>(OnUnanchor);
        SubscribeLocalEvent<TransformComponent, GotEmaggedEvent>(OnEmag);
        SubscribeLocalEvent<TransformComponent, WiresActionMessage>(OnWire);
        SubscribeLocalEvent<TransformComponent, AmmoShotEvent>(OnAmmoShot);
        SubscribeLocalEvent<ProjectileComponent, ProjectileHitEvent>(OnProjectileHit);
        SubscribeLocalEvent<TransformComponent, SelfBeforeGunShotEvent>(OnBeforeShot);
        SubscribeNetworkEvent<PropertyWarningAcknowledgedEvent>(OnAcknowledged);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ =>
        {
            _acknowledged.Clear();
            _pending.Clear();
            _alerted.Clear();
            _repeated.Clear();
            _projectileDamage.Clear();
            _shotWindows.Clear();
            _hitscanShots.Clear();
        });
        _players.PlayerStatusChanged += OnStatusChanged;
    }

    public override void Shutdown()
    {
        _players.PlayerStatusChanged -= OnStatusChanged;
        base.Shutdown();
    }

    private void OnDamage(EntityUid uid, TransformComponent transform, ref BeforeDamageChangedEvent args)
    {
        // ProjectileHitEvent already counted this impact. Do not treat the same damage as a melee hit.
        if (args.Origin is { } shooter && _projectileDamage.TryGetValue((shooter, uid), out var tick) && tick == _timing.CurTick)
            return;
        if (args.Origin is { } hitscanUser && _hitscanShots.TryGetValue(hitscanUser, out var shot) && shot.Tick == _timing.CurTick)
        {
            if (!args.Cancelled && args.Damage.AnyPositive())
                CountShot(hitscanUser, uid, shot.Id);
            return;
        }
        if (!args.Cancelled && args.Origin is { } user && args.Damage.DamageDict.Values.Any(value => value > 0))
            TryWarn(user, uid);
    }

    private void OnAmmoShot(EntityUid uid, TransformComponent transform, AmmoShotEvent args)
    {
        if (!HasComp<GunComponent>(uid) || args.FiredProjectiles == null)
            return;
        foreach (var (user, shot) in _hitscanShots.ToArray())
            if (shot.Gun == uid)
                _hitscanShots.Remove(user);
        var shotId = Guid.NewGuid();
        foreach (var projectile in args.FiredProjectiles)
            if (Exists(projectile))
                EnsureComp<PropertyWarningShotComponent>(projectile).Id = shotId;
    }

    private void OnBeforeShot(EntityUid uid, TransformComponent transform, SelfBeforeGunShotEvent args)
    {
        if (!args.Cancelled && args.Ammo.Any(ammo => ammo.Shootable is HitscanPrototype))
            _hitscanShots[args.Shooter] = (args.Gun.Owner, _timing.CurTick, Guid.NewGuid());
    }

    private void OnProjectileHit(EntityUid uid, ProjectileComponent projectile, ref ProjectileHitEvent args)
    {
        if (args.Shooter is not { } user || !args.Damage.AnyPositive())
            return;
        _projectileDamage[(user, args.Target)] = _timing.CurTick;
        CountShot(user, args.Target, EnsureComp<PropertyWarningShotComponent>(uid).Id);
    }

    private void CountShot(EntityUid user, EntityUid target, Guid id)
    {
        if (!Exists(target) || !IsProperty(target) || !_players.TryGetSessionByEntity(user, out var session)
            || Transform(target).GridUid is not { } grid || FindArea(grid) is not { } area)
            return;
        var key = (session.UserId, grid);
        if (!_shotWindows.TryGetValue(key, out var window))
            _shotWindows[key] = window = new ShotWindow();
        var duration = area.ProjectileWindow > TimeSpan.Zero ? area.ProjectileWindow : TimeSpan.FromSeconds(10);
        window.Hits.RemoveAll(hit => hit.Time < _timing.CurTime - duration);
        if (window.Hits.Any(hit => hit.Id == id))
            return;
        window.Hits.Add((id, _timing.CurTime));
        window.Expires = _timing.CurTime + duration;
        if (window.Hits.Count >= Math.Max(2, area.ProjectileHits))
            TryWarn(user, target);
    }

    public override void Update(float frameTime)
    {
        foreach (var (key, tick) in _projectileDamage.ToArray())
            if (tick != _timing.CurTick)
                _projectileDamage.Remove(key);
        foreach (var (key, window) in _shotWindows.ToArray())
            if (window.Expires < _timing.CurTime)
                _shotWindows.Remove(key);
        foreach (var (user, shot) in _hitscanShots.ToArray())
            if (shot.Tick != _timing.CurTick)
                _hitscanShots.Remove(user);
    }

    private void OnTool(EntityUid uid, TransformComponent transform, ToolUseAttemptEvent args)
    {
        if (!args.Cancelled && uid != args.Tool)
        {
            var action = HasComp<DoorComponent>(uid) && args.Qualities.Contains("Prying")
                ? PropertyWarningAction.Hack : PropertyWarningAction.Dismantle;
            TryWarn(args.User, uid, args.Qualities, action);
        }
    }

    private void OnUnanchor(EntityUid uid, TransformComponent transform, UnanchorAttemptEvent args)
    {
        if (!args.Cancelled)
            TryWarn(args.User, uid, action: PropertyWarningAction.Dismantle);
    }

    private void OnEmag(EntityUid uid, TransformComponent transform, ref GotEmaggedEvent args)
        => TryWarn(args.UserUid, uid, action: PropertyWarningAction.Hack);

    private void OnWire(EntityUid uid, TransformComponent transform, WiresActionMessage args)
    {
        if (args.Action != WiresAction.Mend)
            TryWarn(args.Actor, uid, action: PropertyWarningAction.Hack);
    }

    public bool HasAcknowledged(NetUserId player, EntityUid grid) => _acknowledged.Contains((player, grid));

    /// <summary>Shows a reminder once per player/grid/round. Does not cancel the triggering action.</summary>
    public bool TryWarn(EntityUid user, EntityUid target, IEnumerable<string>? qualities = null,
        PropertyWarningAction action = PropertyWarningAction.Damage)
    {
        if (!Exists(target) || !IsProperty(target) || !_players.TryGetSessionByEntity(user, out var session)
            || Transform(target).GridUid is not { } grid)
            return false;
        var key = (session.UserId, grid);
        if (FindArea(grid, qualities) is not { } area)
            return false;
        NotifyAdmins(user, target, grid, session, area, action);
        if (_acknowledged.Contains(key) || _pending.ContainsKey(key))
            return false;
        var id = Guid.NewGuid();
        _pending[key] = id;
        RaiseNetworkEvent(new PropertyWarningEvent(id, area.Title, area.Message, area.PointName), session.Channel);
        return true;
    }

    private PropertyWarningAreaComponent? FindArea(EntityUid grid, IEnumerable<string>? qualities = null)
    {
        var markers = EntityQueryEnumerator<PropertyWarningAreaComponent, TransformComponent>();
        while (markers.MoveNext(out _, out var area, out var transform))
            if (area.Enabled && transform.GridUid == grid && (qualities == null || area.ToolQualities.Overlaps(qualities)))
                return area;
        return null;
    }

    private void NotifyAdmins(EntityUid user, EntityUid target, EntityUid grid, ICommonSession session,
        PropertyWarningAreaComponent area, PropertyWarningAction action)
    {
        var key = (session.UserId, grid, action);
        var acknowledged = _acknowledged.Contains((session.UserId, grid));
        var repeat = false;
        if (!_alerted.Add(key))
        {
            if (!acknowledged || !_repeated.Add(key))
                return;
            repeat = true;
        }

        var actionName = Loc.GetString(action switch
        {
            PropertyWarningAction.Dismantle => "property-warning-admin-action-dismantle",
            PropertyWarningAction.Hack => "property-warning-admin-action-hack",
            _ => "property-warning-admin-action-damage",
        });
        var point = string.IsNullOrWhiteSpace(area.PointName) ? ToPrettyString(grid) : area.PointName;
        var status = Loc.GetString(acknowledged ? "property-warning-admin-acknowledged" : "property-warning-admin-not-acknowledged");
        var message = Loc.GetString(repeat ? "property-warning-admin-repeat" : "property-warning-admin-first",
            ("player", Name(user)), ("account", session.Name), ("point", point), ("action", actionName),
            ("target", ToPrettyString(target)), ("position", _transform.GetMapCoordinates(target).ToString()), ("status", status));
        _chat.SendAdminAlert(message);
        _adminLogs.Add(LogType.Action, repeat ? LogImpact.Medium : LogImpact.Low,
            $"{ToPrettyString(user):actor} triggered property warning admin alert ({action}, repeat after agreement: {repeat}) on {ToPrettyString(target):target} at grid {ToPrettyString(grid):grid}");
    }

    private bool IsProperty(EntityUid target)
    {
        if (HasComp<MobStateComponent>(target) || HasComp<BodyComponent>(target) || _containers.IsEntityInContainer(target))
            return false;
        return Transform(target).Anchored || HasComp<WallMountComponent>(target) || HasComp<DoorComponent>(target)
            || HasComp<EntityStorageComponent>(target)
            || TryComp<PhysicsComponent>(target, out var physics) && physics.BodyType == BodyType.Static;
    }

    private void OnAcknowledged(PropertyWarningAcknowledgedEvent args, EntitySessionEventArgs session)
    {
        foreach (var (key, id) in _pending.ToArray())
        {
            if (id != args.Id || key.Player != session.SenderSession.UserId)
                continue;
            _pending.Remove(key);
            _acknowledged.Add(key);
            _shotWindows.Remove(key);
            return;
        }
    }

    private void OnStatusChanged(object? sender, SessionStatusEventArgs args)
    {
        if (args.NewStatus != SessionStatus.Disconnected)
            return;
        foreach (var key in _pending.Keys.Where(key => key.Player == args.Session.UserId).ToArray())
            _pending.Remove(key);
    }
}
