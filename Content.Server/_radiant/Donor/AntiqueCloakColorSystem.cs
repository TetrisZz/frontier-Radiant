using Content.Shared._radiant.Donor;
using Content.Shared.ActionBlocker;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Verbs;

namespace Content.Server._radiant.Donor;

public sealed class AntiqueCloakColorSystem : EntitySystem
{
    [Dependency] private readonly ActionBlockerSystem _blocker = default!;
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly InventorySystem _inventory = default!;
    [Dependency] private readonly SharedUserInterfaceSystem _ui = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<AntiqueCloakColorComponent, GetVerbsEvent<AlternativeVerb>>(OnGetVerbs);
        SubscribeLocalEvent<AntiqueCloakColorComponent, AntiqueCloakColorMessage>(OnSetColors);
    }

    private bool CanRecolor(EntityUid user, Entity<AntiqueCloakColorComponent> clothing)
        => _blocker.CanInteract(user, clothing.Owner)
        && (_hands.IsHolding(user, clothing.Owner)
            || _inventory.TryGetSlotEntity(user, clothing.Comp.EquippedSlot, out var item) && item == clothing.Owner);

    private void OnGetVerbs(Entity<AntiqueCloakColorComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        var user = args.User;
        if (!args.CanAccess || !args.CanInteract || !CanRecolor(user, ent))
            return;

        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString(ent.Comp.RecolorText),
            Act = () =>
            {
                if (Exists(ent.Owner) && CanRecolor(user, ent))
                {
                    UpdateState(ent);
                    _ui.TryOpenUi(ent.Owner, AntiqueCloakColorUiKey.Key, user);
                }
            },
        });
    }

    private void OnSetColors(Entity<AntiqueCloakColorComponent> ent, ref AntiqueCloakColorMessage args)
    {
        if (!CanRecolor(args.Actor, ent))
            return;

        var colors = args.Colors;
        if (colors == null && MetaData(ent).EntityPrototype is { } prototype
            && prototype.Components.TryGetValue("AntiqueCloakColor", out var entry)
            && entry.Component is AntiqueCloakColorComponent defaults)
        {
            colors = defaults.Colors;
        }

        if (colors == null || colors.Length != ent.Comp.Channels.Length)
            return;

        var palette = new Color[colors.Length];
        for (var i = 0; i < colors.Length; i++)
        {
            var color = colors[i];
            if (!(color.R is >= 0f and <= 1f && color.G is >= 0f and <= 1f && color.B is >= 0f and <= 1f))
                return;
            palette[i] = color.WithAlpha(1f);
        }

        ent.Comp.Colors = palette;
        Dirty(ent.Owner, ent.Comp);
        UpdateState(ent);
    }

    private void UpdateState(Entity<AntiqueCloakColorComponent> ent)
        => _ui.SetUiState(ent.Owner, AntiqueCloakColorUiKey.Key,
            new AntiqueCloakColorUiState(ent.Comp.Colors, ent.Comp.Channels));
}
