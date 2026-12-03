using System.Linq;
using System.Numerics;
using Content.Client.UserInterface.Controls;
using Content.Shared._radiant.Messenger;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;

namespace Content.Client._radiant.Messenger;

public sealed partial class MessengerUiFragment
{
    private readonly Button _newGroup = new MessengerButton { Name = "MessengerCreateGroup", Text = "+",
        SetSize = new Vector2(24, 24), Disabled = true, ToolTip = Loc.GetString("messenger-group-create") };
    private readonly Button _manageGroup = new MessengerButton { Name = "MessengerGroupMembers", Text = "...",
        SetSize = new Vector2(24, 24), Visible = false, ToolTip = Loc.GetString("messenger-group-members") };
    private FancyWindow? _groupWindow;

    private static bool SameGroups(List<MessengerGroup> first, List<MessengerGroup> second)
        => first.Count == second.Count && first.Zip(second).All(pair => pair.First.Id == pair.Second.Id &&
            pair.First.Name == pair.Second.Name && pair.First.Unread == pair.Second.Unread &&
            pair.First.Preview == pair.Second.Preview && pair.First.Members.SequenceEqual(pair.Second.Members));

    private void AddGroupContact(MessengerGroup group)
    {
        var button = new MessengerContactButton { HorizontalExpand = true, Selected = group.Id == _state?.SelectedGroup };
        var body = new BoxContainer { Orientation = LayoutOrientation.Vertical, HorizontalExpand = true,
            Margin = new Thickness(5, 4) };
        var name = new BoxContainer { HorizontalExpand = true };
        name.AddChild(new Label { Text = group.Name, ClipText = true, HorizontalExpand = true,
            ToolTip = Loc.GetString("messenger-group-contact", ("name", group.Name)) });
        if (group.Unread > 0)
            name.AddChild(new Label { Text = group.Unread > 99 ? "99+" : group.Unread.ToString(),
                FontColorOverride = Color.FromHex("#76D6B5") });
        body.AddChild(name);
        body.AddChild(new Label { Text = group.Preview.Length > 0 ? group.Preview :
            Loc.GetString("messenger-group-member-count", ("count", group.Members.Count)), ClipText = true,
            FontColorOverride = Color.FromHex("#9AA6A7") });
        var row = new BoxContainer { HorizontalExpand = true, SeparationOverride = 0 };
        row.AddChild(new PanelContainer { SetWidth = 3,
            PanelOverride = new StyleBoxFlat { BackgroundColor = Color.FromHex("#83AEDE") } });
        row.AddChild(body);
        button.AddChild(row);
        button.OnPressed += _ => OnMessage?.Invoke(new MessengerUiMessage(MessengerAction.SelectGroup, groupId: group.Id));
        _contacts.AddChild(button);
    }

    private void OpenGroupWindow(Guid? id = null)
    {
        if (_state == null) return;
        var group = _state.Groups.FirstOrDefault(g => g.Id == id);
        if (id != null && group == null) return;
        _groupWindow?.Close();
        var window = _groupWindow = new FancyWindow { Name = "MessengerGroupWindow",
            Title = Loc.GetString(group == null ? "messenger-group-create" : "messenger-group-members"),
            SetSize = new Vector2(340, 390), MinSize = new Vector2(300, 260) };
        var body = new BoxContainer { Orientation = LayoutOrientation.Vertical, HorizontalExpand = true,
            VerticalExpand = true, SeparationOverride = 6, Margin = new Thickness(8) };
        var name = new LineEdit { Name = "MessengerGroupName", PlaceHolder = Loc.GetString("messenger-group-name"),
            HorizontalExpand = true };
        if (group == null) body.AddChild(name);
        else body.AddChild(WrappedName(group.Name, "MessengerGroupTitle"));
        var scroll = new ScrollContainer { HorizontalExpand = true, VerticalExpand = true, HScrollEnabled = false };
        var choices = new BoxContainer { Orientation = LayoutOrientation.Vertical, HorizontalExpand = true, SeparationOverride = 4 };
        scroll.AddChild(choices);
        body.AddChild(scroll);
        if (group != null)
        {
            foreach (var member in group.Members)
                choices.AddChild(WrappedName(member.Name, "MessengerGroupMemberName",
                    Color.FromHex(member.Available ? "#76D6B5" : "#9AA6A7")));
            choices.AddChild(new Label { Text = Loc.GetString("messenger-group-add"), Margin = new Thickness(0, 8, 0, 0) });
        }
        var selected = new Dictionary<NetEntity, CheckBox>();
        foreach (var contact in _state.Contacts.Where(c => c.Available && group?.Members.All(m => m.Address != c.Address) != false))
        {
            var check = new CheckBox { Text = contact.Name, ToolTip = contact.Name, HorizontalExpand = true };
            // The built-in clipped label requests zero width and is not expanded by CheckBox.
            // Keep its text as the checkbox's value, but display a wrapping label in the same row.
            check.Label.Visible = false;
            var row = (BoxContainer)check.Label.Parent!;
            row.HorizontalExpand = true;
            row.AddChild(WrappedName(contact.Name, "MessengerParticipantName"));
            choices.AddChild(check);
            selected.Add(contact.Address, check);
        }
        if (selected.Count == 0) choices.AddChild(new Label { Text = Loc.GetString("messenger-no-contacts") });
        var count = new Label { ClipText = true };
        body.AddChild(count);
        var submit = new MessengerButton { Name = "MessengerGroupSubmit", Disabled = true,
            Text = Loc.GetString(group == null ? "messenger-group-create" : "messenger-group-add"), HorizontalExpand = true };
        body.AddChild(submit);
        void Validate()
        {
            var total = (group?.Members.Count ?? 1) + selected.Count(pair => pair.Value.Pressed);
            count.Text = Loc.GetString("messenger-group-selection-count", ("count", total), ("max", MessengerUiMessage.MaxGroupMembers));
            submit.Disabled = !selected.Values.Any(check => check.Pressed) || total > MessengerUiMessage.MaxGroupMembers ||
                group == null && (string.IsNullOrWhiteSpace(name.Text) || name.Text.Length > MessengerUiMessage.MaxGroupNameLength);
        }
        foreach (var check in selected.Values) check.OnToggled += _ => Validate();
        name.OnTextChanged += _ => Validate();
        submit.OnPressed += _ =>
        {
            OnMessage?.Invoke(new MessengerUiMessage(group == null ? MessengerAction.CreateGroup : MessengerAction.AddGroupMembers,
                text: name.Text, groupId: group?.Id, members: selected.Where(pair => pair.Value.Pressed).Select(pair => pair.Key).ToList()));
            window.Close();
        };
        if (group != null)
        {
            var leave = new MessengerButton { Name = "MessengerGroupLeave", Text = Loc.GetString("messenger-group-leave") };
            leave.OnPressed += _ =>
            {
                OnMessage?.Invoke(new MessengerUiMessage(MessengerAction.LeaveGroup, groupId: group.Id));
                window.Close();
            };
            body.AddChild(leave);
        }
        Validate();
        CompactText(body);
        window.ContentsContainer.AddChild(body);
        window.OnClose += () => { if (_groupWindow == window) _groupWindow = null; window.Dispose(); };
        window.OpenCentered();
    }

    protected override void ExitedTree()
    {
        _groupWindow?.Close();
        base.ExitedTree();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _groupWindow?.Close();
        base.Dispose(disposing);
    }
}
