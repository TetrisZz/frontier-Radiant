using Robust.Shared.GameStates;
using Robust.Shared.Localization;
using Robust.Shared.Serialization;

namespace Content.Shared._radiant.Donor;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(raiseAfterAutoHandleState: true)]
public sealed partial class AntiqueCloakColorComponent : Component
{
    [DataField(required: true), AutoNetworkedField]
    public Color[] Colors = [];

    [DataField(required: true)]
    public LocId[] Channels = [];

    [DataField]
    public string EquippedSlot = "neck";

    [DataField]
    public LocId RecolorText = "antique-cloak-recolor";

    [DataField]
    public bool HasFeminineVariant;
}

[Serializable, NetSerializable]
public enum AntiqueCloakColorUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed class AntiqueCloakColorUiState(Color[] colors, LocId[] channels) : BoundUserInterfaceState
{
    public readonly Color[] Colors = colors;
    public readonly LocId[] Channels = channels;
}

[Serializable, NetSerializable]
public sealed class AntiqueCloakColorMessage(Color[]? colors) : BoundUserInterfaceMessage
{
    public readonly Color[]? Colors = colors;
}
