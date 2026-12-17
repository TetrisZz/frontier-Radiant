using Content.Client.Items.Systems;
using Content.Shared._radiant.Donor;
using Content.Shared.Clothing;
using Content.Shared.Hands;
using Content.Shared.Humanoid;
using Robust.Client.GameObjects;

namespace Content.Client._radiant.Donor;

public sealed class AntiqueCloakColorVisualSystem : EntitySystem
{
    [Dependency] private readonly SpriteSystem _sprites = default!;
    [Dependency] private readonly ItemSystem _items = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<AntiqueCloakColorComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<AntiqueCloakColorComponent, AfterAutoHandleStateEvent>(OnState);
        SubscribeLocalEvent<AntiqueCloakColorComponent, EquipmentVisualsUpdatedEvent>(OnEquipped);
        SubscribeLocalEvent<AntiqueCloakColorComponent, HeldVisualsUpdatedEvent>(OnHeld);
    }

    private void OnStartup(Entity<AntiqueCloakColorComponent> ent, ref ComponentStartup args) => UpdateColors(ent);
    private void OnState(Entity<AntiqueCloakColorComponent> ent, ref AfterAutoHandleStateEvent args) => UpdateColors(ent);

    private void UpdateColors(Entity<AntiqueCloakColorComponent> ent)
    {
        ColorLayers(ent.Owner, ent.Comp.Colors, "antique-cloak-item-");
        _items.VisualsChanged(ent.Owner);
    }

    private void OnEquipped(Entity<AntiqueCloakColorComponent> ent, ref EquipmentVisualsUpdatedEvent args)
    {
        var feminine = ent.Comp.HasFeminineVariant
            && TryComp<HumanoidAppearanceComponent>(args.Equipee, out var appearance)
            && appearance.Sex == Sex.Female;
        var statePrefix = feminine ? "equipped-INNERCLOTHING-female-" : null;
        ColorLayers(args.Equipee, ent.Comp.Colors, $"antique-cloak-{args.Slot}-", args.RevealedLayers, statePrefix);
    }

    private void OnHeld(Entity<AntiqueCloakColorComponent> ent, ref HeldVisualsUpdatedEvent args)
    {
        ColorLayers(args.User, ent.Comp.Colors, "antique-cloak-left-", args.RevealedLayers);
        ColorLayers(args.User, ent.Comp.Colors, "antique-cloak-right-", args.RevealedLayers);
    }

    private void ColorLayers(EntityUid entity, Color[] colors, string prefix, HashSet<string>? revealed = null,
        string? statePrefix = null)
    {
        if (!TryComp<SpriteComponent>(entity, out var sprite))
            return;

        for (var i = 0; i < colors.Length; i++)
        {
            var key = prefix + (i + 1);
            if ((revealed == null || revealed.Contains(key))
                && _sprites.LayerMapTryGet((entity, sprite), key, out var index, false))
            {
                if (statePrefix != null)
                    _sprites.LayerSetRsiState((entity, sprite), index, statePrefix + (i + 1));

                _sprites.LayerSetColor((entity, sprite), index, colors[i]);
            }
        }
    }
}
