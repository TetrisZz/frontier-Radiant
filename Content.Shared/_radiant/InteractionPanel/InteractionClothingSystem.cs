using Content.Shared.Chat.Prototypes;
using Content.Shared.Inventory;
using Content.Shared.Item.ItemToggle.Components;
using Content.Shared.Tag;
using Robust.Shared.Prototypes;

namespace Content.Shared.Interaction.Panel;

/// <summary>Clothing restrictions shared by the panel and authoritative execution.</summary>
public sealed class InteractionClothingSystem : EntitySystem
{
    [Dependency] private readonly InventorySystem _inventory = default!;
    [Dependency] private readonly TagSystem _tags = default!;

    public EntityUid? GetTiedNeckwear(EntityUid? target, ProtoId<TagPrototype> tag)
    {
        if (target is not { } wearer
            || !_inventory.TryGetSlotEntity(wearer, "neck", out var accessory)
            || !_tags.HasTag(accessory.Value, tag)
            || !TryComp<ItemToggleComponent>(accessory, out var toggle)
            || !toggle.Activated)
            return null;

        return accessory;
    }

    public bool IsBlocked(EntityUid user, EntityUid? target, InteractionPrototype prototype, out bool targetBlocked)
    {
        targetBlocked = false;
        if (HasClothing(user, prototype.UserBlockedClothingSlots ?? prototype.RequiredClothingSlots))
            return true;
        if (target is not { } partner)
            return false;
        targetBlocked = prototype.TargetBlockedClothingSlots is { } targetSlots
            ? HasClothing(partner, targetSlots)
            : HasClothing(partner, prototype.RequiredClothingSlots)
              || HasClothing(partner, prototype.OneRequiredClothingSlots);
        return targetBlocked;
    }

    private bool HasClothing(EntityUid entity, List<string>? slots)
    {
        if (slots == null)
            return false;
        foreach (var slot in slots)
        {
            if (_inventory.TryGetSlotEntity(entity, slot, out _))
                return true;
        }
        return false;
    }
}
