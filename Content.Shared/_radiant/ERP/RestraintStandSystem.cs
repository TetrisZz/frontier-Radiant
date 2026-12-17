using System.Linq;
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.DetailExaminable;
using Content.Shared.Interaction.Events;
using Content.Shared.Item;
using Content.Shared.Popups;
using Content.Shared.Throwing;
using Robust.Shared.Containers;

namespace Content.Shared._radiant.ERP;

public sealed class RestraintStandSystem : EntitySystem
{
    [Dependency] private readonly SharedBuckleSystem _buckle = default!;
    [Dependency] private readonly ItemSlotsSystem _slots = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<RestraintStandComponent, StrapAttemptEvent>(OnStrapAttempt);
        SubscribeLocalEvent<RestraintStandComponent, StrappedEvent>(OnStrapped);
        SubscribeLocalEvent<RestraintStandComponent, UnstrappedEvent>(OnUnstrapped);
        SubscribeLocalEvent<RestraintStandComponent, EntRemovedFromContainerMessage>(OnRopeRemoved);

        SubscribeLocalEvent<BuckleComponent, InteractionAttemptEvent>(OnInteractionAttempt);
        SubscribeLocalEvent<BuckleComponent, UseAttemptEvent>(OnHandAction);
        SubscribeLocalEvent<BuckleComponent, PickupAttemptEvent>(OnHandAction);
        SubscribeLocalEvent<BuckleComponent, AttackAttemptEvent>(OnHandAction);
        SubscribeLocalEvent<BuckleComponent, ThrowAttemptEvent>(OnHandAction);
    }

    private void OnStrapAttempt(Entity<RestraintStandComponent> stand, ref StrapAttemptEvent args)
    {
        if (args.Cancelled)
            return;

        if (args.Strap.Comp.BuckledEntities.Count > 0)
        {
            args.Cancelled = true;
            return;
        }

        if (DisallowsRoleplay(args.Buckle) || args.User is { } actor && DisallowsRoleplay(actor))
        {
            args.Cancelled = true;
            if (args.Popup && args.User is { } user)
                _popup.PopupClient(Loc.GetString("restraint-stand-roleplay-disabled"), stand, user);
            return;
        }

        if (stand.Comp.RopeSlot is not { } slot || _slots.GetItemOrNull(stand, slot) != null)
            return;

        args.Cancelled = true;
        if (args.Popup && args.User is { } operatorUid)
            _popup.PopupClient(Loc.GetString("restraint-stand-needs-rope"), stand, operatorUid);
    }

    private bool DisallowsRoleplay(EntityUid entity)
    {
        return TryComp<DetailExaminableComponent>(entity, out var detail)
            && detail.ERPStatus == EnumERPStatus.NO;
    }

    private void OnStrapped(Entity<RestraintStandComponent> stand, ref StrappedEvent args)
    {
        if (stand.Comp.RopeSlot is { } slot)
            _slots.SetLock(stand, slot, true);
    }

    private void OnUnstrapped(Entity<RestraintStandComponent> stand, ref UnstrappedEvent args)
    {
        if (stand.Comp.RopeSlot is { } slot)
            _slots.SetLock(stand, slot, false);
    }

    private void OnRopeRemoved(Entity<RestraintStandComponent> stand, ref EntRemovedFromContainerMessage args)
    {
        if (stand.Comp.RopeSlot != args.Container.ID || !TryComp<StrapComponent>(stand, out var strap))
            return;

        foreach (var occupant in strap.BuckledEntities.ToArray())
            _buckle.Unbuckle(occupant, null);
    }

    private void OnInteractionAttempt(Entity<BuckleComponent> entity, ref InteractionAttemptEvent args)
    {
        // The occupant can still click the stand itself to release the restraints.
        if (entity.Comp.BuckledTo is { } stand && args.Target != stand && HasComp<RestraintStandComponent>(stand))
            args.Cancelled = true;
    }

    private void OnHandAction(EntityUid uid, BuckleComponent buckle, CancellableEntityEventArgs args)
    {
        if (buckle.BuckledTo is { } stand && HasComp<RestraintStandComponent>(stand))
            args.Cancel();
    }
}
