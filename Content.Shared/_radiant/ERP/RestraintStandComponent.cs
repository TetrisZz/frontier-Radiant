using Robust.Shared.GameStates;

namespace Content.Shared._radiant.ERP;

[RegisterComponent, NetworkedComponent]
public sealed partial class RestraintStandComponent : Component
{
    /// <summary>
    /// If set, this item slot must contain a rope before anyone can use the stand.
    /// </summary>
    [DataField]
    public string? RopeSlot;
}
