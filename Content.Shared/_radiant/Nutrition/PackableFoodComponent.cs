using Robust.Shared.GameStates;

namespace Content.Shared._radiant.Nutrition;

/// <summary>
/// Marks food that can be stored in takeaway packaging.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class PackableFoodComponent : Component;
