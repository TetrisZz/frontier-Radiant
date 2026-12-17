using Content.Shared.EntityTable;
using Robust.Shared.Prototypes;

namespace Content.Shared.Procedural.Loot;

/// <summary>
/// Spawned inside of a salvage mission.
/// </summary>
[Prototype]
public sealed partial class SalvageLootPrototype : IPrototype
{
    [IdDataField] public string ID { get; private set; } = default!;

    /// <summary>
    /// Should this loot always spawn if possible. Used for stuff such as ore.
    /// </summary>
    [DataField("guaranteed")] public bool Guaranteed;

    /// <summary>
    /// All of the loot rules
    /// </summary>
    [DataField("loots")]
    public List<IDungeonLoot> LootRules = new();

    /// <summary>
    /// An optional loot table rolled once after generating ordinary dungeon loot.
    /// </summary>
    [DataField]
    public ProtoId<EntityTablePrototype>? BonusLoot;
}
