using Content.Shared.CartridgeLoader;
using Robust.Shared.Serialization;

namespace Content.Shared._radiant.Messenger;

[Serializable, NetSerializable]
public sealed class MessengerUiState : BoundUserInterfaceState
{
    public readonly List<MessengerContact> Contacts;
    public readonly List<MessengerMessage> Messages;
    public readonly NetEntity? Selected;
    public readonly bool Muted;
    public readonly string? Error;
    public readonly List<MessengerGroup> Groups;
    public readonly Guid? SelectedGroup;

    public MessengerUiState(List<MessengerContact> contacts, List<MessengerMessage> messages,
        NetEntity? selected, bool muted, string? error, List<MessengerGroup>? groups = null, Guid? selectedGroup = null)
    {
        Contacts = contacts;
        Messages = messages;
        Selected = selected;
        Muted = muted;
        Error = error;
        Groups = groups ?? new();
        SelectedGroup = selectedGroup;
    }
}

[Serializable, NetSerializable]
public sealed record MessengerContact(NetEntity Address, string Name, bool Available, int Unread, string Preview);

[Serializable, NetSerializable]
public sealed record MessengerMessage(NetEntity Peer, string PeerName, string Text, TimeSpan Time, bool Incoming,
    Guid? GroupId = null);

[Serializable, NetSerializable]
public sealed record MessengerGroup(Guid Id, string Name, List<MessengerContact> Members, int Unread, string Preview);

[Serializable, NetSerializable]
public enum MessengerAction : byte
{
    Select,
    Send,
    ToggleMute,
    CreateGroup,
    SelectGroup,
    AddGroupMembers,
    LeaveGroup,
}

[Serializable, NetSerializable]
public sealed class MessengerUiMessage : CartridgeMessageEvent
{
    public const int MaxLength = 500;
    public const int MaxGroupNameLength = 48;
    public const int MaxGroupMembers = 16;
    public const int MaxGroupsPerPda = 16;
    public readonly MessengerAction Action;
    public readonly NetEntity? Target;
    public readonly string Text;
    public readonly Guid? GroupId;
    public readonly List<NetEntity> Members;

    public MessengerUiMessage(MessengerAction action, NetEntity? target = null, string text = "",
        Guid? groupId = null, List<NetEntity>? members = null)
    {
        Action = action;
        Target = target;
        Text = text;
        GroupId = groupId;
        Members = members ?? new();
    }
}
