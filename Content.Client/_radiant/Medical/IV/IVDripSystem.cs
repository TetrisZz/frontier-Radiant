using System;
using System.Numerics;
using Content.Shared._radiant.Medical.IV;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Enums;

namespace Content.Client._radiant.Medical.IV;

public sealed class IVDripSystem : SharedIVDripSystem
{
    [Dependency] private readonly IOverlayManager _overlays = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<IVDripComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<IVDripComponent, AfterAutoHandleStateEvent>(OnState);
        _overlays.AddOverlay(new IVDripOverlay(EntityManager));
    }

    public override void Shutdown()
    {
        _overlays.RemoveOverlay<IVDripOverlay>();
        base.Shutdown();
    }

    private void OnStartup(Entity<IVDripComponent> ent, ref ComponentStartup args) => UpdateVisuals(ent);
    private void OnState(Entity<IVDripComponent> ent, ref AfterAutoHandleStateEvent args) => UpdateVisuals(ent);

    private void UpdateVisuals(Entity<IVDripComponent> ent)
    {
        if (!TryComp<SpriteComponent>(ent, out var sprite))
            return;
        var showFlow = ent.Comp.HasBag && ent.Comp.Flowing;
        sprite.LayerSetVisible(IVDripVisuals.Flow, showFlow);
        if (showFlow)
            sprite.LayerSetState(IVDripVisuals.Flow, ent.Comp.Injecting ? "inject_flow" : "draw_flow");

        sprite.LayerSetVisible(IVDripVisuals.Bag, ent.Comp.HasBag);
        var hasLiquid = ent.Comp.HasBag && ent.Comp.FillPercentage > 0;
        sprite.LayerSetVisible(IVDripVisuals.Liquid, hasLiquid);
        if (!hasLiquid)
            return;

        var level = (Math.Clamp(ent.Comp.FillPercentage, 1, 100) + 19) / 20;
        sprite.LayerSetState(IVDripVisuals.Liquid, $"liquid-{level}");
        sprite.LayerSetColor(IVDripVisuals.Liquid, ent.Comp.FillColor);
    }
}

public sealed class IVDripOverlay(IEntityManager entities) : Overlay
{
    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowEntities;

    protected override void Draw(in OverlayDrawArgs args)
    {
        var transforms = entities.System<SharedTransformSystem>();
        var query = entities.EntityQueryEnumerator<IVDripComponent>();
        while (query.MoveNext(out var stand, out var iv))
        {
            if (iv.AttachedTo is not { } patient || !entities.EntityExists(patient))
                continue;
            var from = transforms.GetMapCoordinates(stand);
            var to = transforms.GetMapCoordinates(patient);
            if (from.MapId != args.MapId || to.MapId != args.MapId || !from.InRange(to, iv.Range))
                continue;
            args.WorldHandle.DrawLine(from.Position + new Vector2(0.23f, 0.26f),
                to.Position + new Vector2(0.1f, 0.1f), Color.FromHex("#B7DDE0"));
        }
    }
}
