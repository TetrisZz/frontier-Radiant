using Content.Shared.Flash;
using Content.Shared.Flash.Components;
using Content.Shared.Inventory;
using Content.Shared.Trigger.Components.Effects;

namespace Content.Shared.Trigger.Systems;

public sealed class FlashOnTriggerSystem : EntitySystem
{
    [Dependency] private readonly SharedFlashSystem _flash = default!;
    [Dependency] private readonly InventorySystem _inventory = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<FlashOnTriggerComponent, TriggerEvent>(OnTrigger);
    }

    private void OnTrigger(Entity<FlashOnTriggerComponent> ent, ref TriggerEvent args)
    {
        if (args.Key != null && !ent.Comp.KeysIn.Contains(args.Key))
            return;

        var target = ent.Comp.TargetUser ? args.User : ent.Owner;

        if (target == null)
            return;

        if (ent.Comp.NeedStunFlashImmunity)
        {
            _flash.FlashArea(
                target.Value,
                args.User,
                ent.Comp.Range,
                ent.Comp.Duration,
                probability: ent.Comp.Probability,
                ignoreFlashImmunity: true,
                targetFilter: entity => !(
                    HasStunFlashImmunity(entity) &&
                    HasFlashImmunity(entity)));
        }
        else
        {
            _flash.FlashArea(
                target.Value,
                args.User,
                ent.Comp.Range,
                ent.Comp.Duration,
                probability: ent.Comp.Probability);
        }

        args.Handled = true;
    }

    private bool HasStunFlashImmunity(EntityUid target)
    {
        if (TryComp<StunFlashImmunityComponent>(target, out var immunity) && immunity.Enabled)
            return true;

        if (_inventory.TryGetSlotEntity(target, "head", out var head) &&
            TryComp<StunFlashImmunityComponent>(head.Value, out immunity) &&
            immunity.Enabled)
            return true;

        return false;
    }

    private bool HasFlashImmunity(EntityUid target)
    {
        if (TryComp<FlashImmunityComponent>(target, out var immunity) && immunity.Enabled)
            return true;

        string[] slots = { "head", "mask", "eyes" };

        foreach (var slot in slots)
        {
            if (_inventory.TryGetSlotEntity(target, slot, out var item) &&
                TryComp<FlashImmunityComponent>(item.Value, out immunity) &&
                immunity.Enabled)
                return true;
        }

        return false;
    }
}
