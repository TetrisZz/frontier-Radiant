using System.Linq;
using Content.Shared._radiant.Messenger;
using Content.Shared.Database;
using Content.Shared.PDA;
using Robust.Shared.Utility;

namespace Content.Server._radiant.Messenger;

public sealed partial class MessengerCartridgeSystem
{
    private sealed record GroupConversation(Guid Id, string Name, HashSet<NetEntity> Members);
    private readonly Dictionary<Guid, GroupConversation> _groups = new();

    private bool TryGetGroup(EntityUid pda, Guid? id, out GroupConversation group)
    {
        group = default!;
        return id != null && _groups.TryGetValue(id.Value, out group!) && group.Members.Contains(GetNetEntity(pda));
    }

    private bool CanChangeGroup(EntityUid pda, MessengerCartridgeComponent comp)
    {
        if (!IsContactAvailable(pda)) return false;
        if (_timing.CurTime >= comp.NextGroupAction) return true;
        comp.Error = "messenger-error-rate";
        return false;
    }

    private bool ValidateMembers(MessengerCartridgeComponent comp, List<NetEntity> requested,
        HashSet<NetEntity> existing, out HashSet<NetEntity> members)
    {
        members = new();
        if (requested.Count > MessengerUiMessage.MaxGroupMembers)
        {
            comp.Error = "messenger-error-group-members";
            return false;
        }
        members.UnionWith(requested.Where(id => !existing.Contains(id)));
        if (members.Count == 0 ||
            members.Count + existing.Count > MessengerUiMessage.MaxGroupMembers)
        {
            comp.Error = "messenger-error-group-members";
            return false;
        }
        foreach (var member in members)
        {
            if (!TryGetEntity(member, out var uid) || uid == null || !IsContactAvailable(uid.Value))
            {
                comp.Error = "messenger-error-offline";
                return false;
            }
            if (_groups.Values.Count(g => g.Members.Contains(member)) >= MessengerUiMessage.MaxGroupsPerPda)
            {
                comp.Error = "messenger-error-group-limit";
                return false;
            }
        }
        return true;
    }

    private void CreateGroup(EntityUid pda, MessengerCartridgeComponent comp, MessengerUiMessage message, EntityUid actor)
    {
        if (!CanChangeGroup(pda, comp)) return;
        if (string.IsNullOrWhiteSpace(message.Text) || message.Text.Length > MessengerUiMessage.MaxGroupNameLength)
        {
            comp.Error = "messenger-error-group-name";
            return;
        }
        var name = new string(message.Text.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            comp.Error = "messenger-error-group-name";
            return;
        }
        var address = GetNetEntity(pda);
        if (_groups.Count >= 256 || _groups.Values.Count(g => g.Members.Contains(address)) >= MessengerUiMessage.MaxGroupsPerPda)
        {
            comp.Error = "messenger-error-group-limit";
            return;
        }
        if (!ValidateMembers(comp, message.Members, [address], out var members)) return;
        members.Add(address);
        var group = new GroupConversation(Guid.NewGuid(), name, members);
        _groups.Add(group.Id, group);
        comp.Selected = null;
        comp.SelectedGroup = group.Id;
        comp.NextGroupAction = _timing.CurTime + TimeSpan.FromSeconds(1);
        _logs.Add(LogType.PdaInteract, LogImpact.Low,
            $"{ToPrettyString(actor)} created PDA group '{name}' ({group.Id}) with {MemberNames(group)}.");
        NotifyMembers(group, "messenger-group-invited");
        RefreshGroup(group);
    }

    private void AddGroupMembers(EntityUid pda, MessengerCartridgeComponent comp, MessengerUiMessage message, EntityUid actor)
    {
        if (!CanChangeGroup(pda, comp) || comp.SelectedGroup != message.GroupId ||
            !TryGetGroup(pda, message.GroupId, out var group) ||
            !ValidateMembers(comp, message.Members, group.Members, out var members)) return;
        group.Members.UnionWith(members);
        comp.NextGroupAction = _timing.CurTime + TimeSpan.FromSeconds(1);
        _logs.Add(LogType.PdaInteract, LogImpact.Low,
            $"{ToPrettyString(actor)} added {string.Join(", ", members.Select(MemberName))} to PDA group '{group.Name}' ({group.Id}).");
        NotifyMembers(group, "messenger-group-invited", members);
        RefreshGroup(group);
    }

    private void LeaveGroup(EntityUid pda, MessengerCartridgeComponent comp, MessengerUiMessage message, EntityUid actor)
    {
        if (!TryGetGroup(pda, message.GroupId, out var group)) return;
        group.Members.Remove(GetNetEntity(pda));
        comp.Messages.RemoveAll(m => m.GroupId == group.Id);
        comp.GroupUnread.Remove(group.Id);
        if (comp.SelectedGroup == group.Id) comp.SelectedGroup = null;
        _logs.Add(LogType.PdaInteract, LogImpact.Low,
            $"{ToPrettyString(actor)} left PDA group '{group.Name}' ({group.Id}).");
        if (group.Members.Count == 0) _groups.Remove(group.Id);
        else RefreshGroup(group);
    }

    private void SendGroup(EntityUid pda, MessengerCartridgeComponent comp, MessengerUiMessage message, EntityUid actor)
    {
        if (comp.SelectedGroup != message.GroupId || !TryGetGroup(pda, message.GroupId, out var group) ||
            !IsContactAvailable(pda) || string.IsNullOrEmpty(message.Text) || message.Text.Length > MessengerUiMessage.MaxLength)
            return;
        var text = new string(message.Text.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (text.Length == 0) return;
        if (_timing.CurTime < comp.NextSend) { comp.Error = "messenger-error-rate"; return; }
        comp.NextSend = _timing.CurTime + TimeSpan.FromSeconds(1);
        var address = GetNetEntity(pda);
        var senderName = Comp<PdaComponent>(pda).OwnerName!;
        foreach (var member in group.Members)
        {
            if (!TryGetEntity(member, out var target) || target == null || !Exists(target.Value) ||
                !_loader.TryGetProgram<MessengerCartridgeComponent>(target.Value, out var program, out var receiver)) continue;
            var incoming = member != address;
            Append(receiver, new MessengerMessage(address, senderName, text, _timing.CurTime, incoming, group.Id));
            if (incoming && (receiver.SelectedGroup != group.Id || !IsActive(program.Value, target.Value)))
                receiver.GroupUnread[group.Id] = Math.Min(receiver.GroupUnread.GetValueOrDefault(group.Id) + 1,
                    receiver.Messages.Count(m => m.GroupId == group.Id && m.Incoming));
            if (incoming && !receiver.Muted && IsContactAvailable(target.Value))
                _loader.SendNotification(target.Value, Loc.GetString("messenger-group-notification",
                    ("group", FormattedMessage.EscapeText(group.Name)), ("name", FormattedMessage.EscapeText(senderName))), text);
        }
        _logs.Add(LogType.PdaInteract, LogImpact.Low,
            $"{ToPrettyString(actor)} sent a PDA message as {senderName} to group '{group.Name}' ({group.Id}), members {MemberNames(group)}: {text}");
        RefreshGroup(group);
    }

    private string MemberName(NetEntity address) => TryGetEntity(address, out var uid) && uid != null &&
        TryComp<PdaComponent>(uid, out var pda) ? pda.OwnerName ?? address.ToString() : address.ToString();

    private string MemberNames(GroupConversation group) => string.Join(", ", group.Members.Select(MemberName));

    private List<MessengerGroup> GroupContacts(EntityUid pda, MessengerCartridgeComponent comp)
        => _groups.Values.Where(g => g.Members.Contains(GetNetEntity(pda)))
            .OrderByDescending(g => comp.GroupUnread.GetValueOrDefault(g.Id) > 0)
            .ThenByDescending(g => comp.Messages.LastOrDefault(m => m.GroupId == g.Id)?.Time ?? TimeSpan.Zero)
            .Select(g => new MessengerGroup(g.Id, g.Name, g.Members.Select(member => new MessengerContact(member,
                MemberName(member), TryGetEntity(member, out var uid) && uid != null && IsContactAvailable(uid.Value), 0, "")).ToList(),
                comp.GroupUnread.GetValueOrDefault(g.Id), comp.Messages.LastOrDefault(m => m.GroupId == g.Id)?.Text ?? ""))
            .ToList();

    private void NotifyMembers(GroupConversation group, string key, HashSet<NetEntity>? members = null)
    {
        foreach (var member in members ?? group.Members)
            if (TryGetEntity(member, out var uid) && uid != null && IsContactAvailable(uid.Value) &&
                _loader.TryGetProgram<MessengerCartridgeComponent>(uid.Value, out _, out var receiver) && !receiver.Muted)
                _loader.SendNotification(uid.Value, Loc.GetString(key, ("group", FormattedMessage.EscapeText(group.Name))), "");
    }

    private void RefreshGroup(GroupConversation group)
    {
        foreach (var member in group.Members)
            if (TryGetEntity(member, out var uid) && uid != null && Exists(uid.Value) &&
                _loader.TryGetProgram<MessengerCartridgeComponent>(uid.Value, out var program, out var receiver))
                Refresh(program.Value, uid.Value, receiver);
    }

    private void PruneGroups()
    {
        foreach (var group in _groups.Values.ToArray())
        {
            group.Members.RemoveWhere(member => !TryGetEntity(member, out var uid) || uid == null ||
                !Exists(uid.Value) || !_loader.HasProgram<MessengerCartridgeComponent>(uid.Value));
            if (group.Members.Count == 0) _groups.Remove(group.Id);
        }
    }
}
