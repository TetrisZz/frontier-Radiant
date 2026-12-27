using Robust.Shared.GameStates;

namespace Content.Shared.Flash.Components;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class StunFlashImmunityComponent : Component
{
    [DataField, AutoNetworkedField]
    public bool Enabled = true;
}