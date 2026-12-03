using System.Linq;
using Content.Shared._radiant.Messenger;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Utility;
using Robust.Shared.Timing;
using System.Numerics;

namespace Content.Client._radiant.Messenger;

public sealed partial class MessengerUiFragment : BoxContainer
{
    public event Action<MessengerUiMessage>? OnMessage;
    private readonly BoxContainer _contacts = new() { Name = "MessengerContacts", HorizontalExpand = true, Orientation = LayoutOrientation.Vertical, SeparationOverride = 2 };
    private readonly BoxContainer _messages = new() { Name = "MessengerMessages", HorizontalExpand = true, Orientation = LayoutOrientation.Vertical, SeparationOverride = 4 };
    private readonly LineEdit _search = new() { PlaceHolder = Loc.GetString("messenger-search") };
    private readonly LineEdit _input = new() { Name = "MessengerInput", PlaceHolder = Loc.GetString("messenger-input"), HorizontalExpand = true };
    private readonly Button _dialogsTab = new MessengerButton { Name = "MessengerDialogsTab", ToggleMode = true, HorizontalExpand = true, SetHeight = 28, Text = Loc.GetString("messenger-tab-dialogs") };
    private readonly Button _contactsTab = new MessengerButton { Name = "MessengerContactsTab", ToggleMode = true, Pressed = true, HorizontalExpand = true, SetHeight = 28, Text = Loc.GetString("messenger-tab-contacts") };
    private readonly Label _online = new() { ClipText = true, FontColorOverride = Color.FromHex("#A5B2BC") };
    private readonly Label _length = new() { HorizontalAlignment = HAlignment.Right, FontColorOverride = Color.FromHex("#A5B2BC") };
    private readonly Label _title = new() { ClipText = true, HorizontalExpand = true };
    private readonly Label _status = new() { ClipText = true, FontColorOverride = Color.FromHex("#93ACA5") };
    private readonly Label _error = new() { FontColorOverride = Color.FromHex("#E6A18B"), ClipText = true };
    private readonly Button _mute = new MessengerNotificationButton { Name = "MessengerNotifications", ToggleMode = true, Pressed = true, SetSize = new Vector2(24, 24) };
    private readonly TextureButton _send = new MessengerSendButton()
    {
        TexturePath = "/Textures/Interface/Default/filled_right_arrow.svg.192dpi.png",
        Name = "MessengerSend",
        SetSize = new System.Numerics.Vector2(28, 28),
        ToolTip = Loc.GetString("messenger-send"),
    };
    private readonly ScrollContainer _scroll;
    private readonly PanelContainer _sidebar;
    private MessengerUiState? _state;
    private bool _scrollToEnd;
    private bool _showContacts = true;
    private readonly Dictionary<NetEntity, string> _drafts = new();
    private readonly Dictionary<Guid, string> _groupDrafts = new();
    private readonly List<(PanelContainer Panel, RichTextLabel Text, RichTextLabel? Author)> _bubbles = new();

    public MessengerUiFragment()
    {
        HorizontalExpand = VerticalExpand = true;
        Orientation = LayoutOrientation.Vertical;
        SeparationOverride = 0;
        var body = new BoxContainer { HorizontalExpand = true, VerticalExpand = true, SeparationOverride = 1 };
        AddChild(body);
        var sidebar = new BoxContainer { Orientation = LayoutOrientation.Vertical, SeparationOverride = 4 };
        var sidebarHeader = new BoxContainer { HorizontalExpand = true, SeparationOverride = 4 };
        _online.HorizontalExpand = true;
        sidebarHeader.AddChild(_online);
        sidebarHeader.AddChild(_newGroup);
        sidebarHeader.AddChild(_mute);
        sidebar.AddChild(sidebarHeader);
        sidebar.AddChild(_search);
        var tabs = new BoxContainer { Name = "MessengerTabs", HorizontalExpand = true, SeparationOverride = 4 };
        var tabGroup = new ButtonGroup();
        _dialogsTab.Group = _contactsTab.Group = tabGroup;
        tabs.AddChild(_dialogsTab);
        tabs.AddChild(_contactsTab);
        sidebar.AddChild(tabs);
        var contactScroll = new ScrollContainer { VerticalExpand = true, HScrollEnabled = false };
        contactScroll.AddChild(_contacts);
        sidebar.AddChild(contactScroll);
        var sidePanel = _sidebar = Panel("#202628", sidebar, 6);
        sidePanel.Name = "MessengerSidebar";
        sidePanel.HorizontalExpand = false;
        sidePanel.RectClipContent = true;
        sidePanel.MinWidth = sidePanel.MaxWidth = 184;
        body.AddChild(sidePanel);

        var conversation = new BoxContainer { Orientation = LayoutOrientation.Vertical, HorizontalExpand = true, SeparationOverride = 4 };
        var header = new BoxContainer { HorizontalExpand = true, SeparationOverride = 4, MinHeight = 24 };
        header.AddChild(_title);
        header.AddChild(_status);
        header.AddChild(_manageGroup);
        conversation.AddChild(header);
        _scroll = new ScrollContainer { VerticalExpand = true, HScrollEnabled = false, ReserveScrollbarSpace = true };
        _scroll.AddChild(_messages);
        conversation.AddChild(_scroll);
        conversation.AddChild(_error);
        var composer = new BoxContainer { Name = "MessengerComposer", HorizontalExpand = true, SeparationOverride = 6, MinHeight = 28 };
        composer.AddChild(_input);
        composer.AddChild(_length);
        composer.AddChild(_send);
        conversation.AddChild(composer);
        var conversationPanel = Panel("#171C1E", conversation, 6);
        conversationPanel.Name = "MessengerConversation";
        body.AddChild(conversationPanel);
        _input.Editable = false;
        CompactText(this);
        UpdateSend();
        _search.OnTextChanged += _ => RenderContacts();
        _dialogsTab.OnToggled += args => { if (args.Pressed) SetContactView(false); };
        _contactsTab.OnToggled += args => { if (args.Pressed) SetContactView(true); };
        _input.OnTextEntered += _ => Send();
        _send.OnPressed += _ => Send();
        _mute.OnPressed += _ => OnMessage?.Invoke(new MessengerUiMessage(MessengerAction.ToggleMute));
        _newGroup.OnPressed += _ => OpenGroupWindow();
        _manageGroup.OnPressed += _ => OpenGroupWindow(_state?.SelectedGroup);
        _input.OnTextChanged += _ =>
        {
            if (_input.Text.Length > MessengerUiMessage.MaxLength)
                _input.Text = _input.Text[..MessengerUiMessage.MaxLength];
            UpdateSend();
        };
    }

    protected override Vector2 MeasureOverride(Vector2 availableSize)
    {
        _sidebar.MinWidth = _sidebar.MaxWidth = Math.Clamp(availableSize.X * 0.32f, 184, 200);
        return base.MeasureOverride(availableSize);
    }

    private static void CompactText(Control control)
    {
        if (control is Label or RichTextLabel or LineEdit)
            control.AddStyleClass("MessengerCompactText");
        foreach (var child in control.Children) CompactText(child);
    }

    private static RichTextLabel WrappedName(string text, string controlName, Color? color = null)
    {
        var label = new RichTextLabel { Name = controlName, HorizontalExpand = true, ToolTip = text };
        var message = new FormattedMessage();
        message.PushColor(color ?? Color.White);
        message.AddText(text);
        message.Pop();
        label.SetMessage(message);
        return label;
    }

    private void SetContactView(bool contacts)
    {
        _showContacts = contacts;
        _contactsTab.Pressed = contacts;
        _dialogsTab.Pressed = !contacts;
        RenderContacts();
    }

    private static PanelContainer Panel(string color, Control content, int padding)
    {
        var panel = new PanelContainer
        {
            HorizontalExpand = true,
            PanelOverride = new StyleBoxFlat { BackgroundColor = Color.FromHex(color) },
        };
        content.Margin = new Thickness(padding);
        panel.AddChild(content);
        return panel;
    }

    public void UpdateState(MessengerUiState state)
    {
        var selectionChanged = _state?.Selected != state.Selected || _state?.SelectedGroup != state.SelectedGroup;
        var contactsChanged = _state == null || selectionChanged || !_state.Contacts.SequenceEqual(state.Contacts) || !SameGroups(_state.Groups, state.Groups);
        var changed = selectionChanged || _state == null || !_state.Messages.SequenceEqual(state.Messages);
        var followMessages = selectionChanged ||
            _scroll.VScroll >= _messages.Size.Y - _scroll.Size.Y - 24 ||
            changed && state.Messages.LastOrDefault() is { Incoming: false };
        if (selectionChanged)
        {
            if (_state?.SelectedGroup is { } previousGroup)
                _groupDrafts[previousGroup] = _input.Text;
            else if (_state?.Selected is { } previous)
            {
                if (string.IsNullOrEmpty(_input.Text))
                    _drafts.Remove(previous);
                else
                    _drafts[previous] = _input.Text;
            }
            _input.Text = state.SelectedGroup is { } nextGroup ? _groupDrafts.GetValueOrDefault(nextGroup, "") :
                state.Selected is { } next ? _drafts.GetValueOrDefault(next, "") : "";
        }
        else if (changed && state.Messages.LastOrDefault() is { Incoming: false } last && last.Text == _input.Text.Trim())
        {
            _input.Clear();
            if (state.Selected is { } delivered)
                _drafts.Remove(delivered);
            if (state.SelectedGroup is { } deliveredGroup)
                _groupDrafts.Remove(deliveredGroup);
        }
        _state = state;
        _online.Text = Loc.GetString("messenger-online-count", ("count", state.Contacts.Count(c => c.Available)));
        _mute.Pressed = !state.Muted;
        _mute.ToolTip = Loc.GetString(state.Muted ? "messenger-unmute" : "messenger-mute");
        var contact = state.Contacts.FirstOrDefault(c => c.Address == state.Selected);
        var group = state.Groups.FirstOrDefault(g => g.Id == state.SelectedGroup);
        _newGroup.Disabled = !state.Contacts.Any(c => c.Available);
        _manageGroup.Visible = group != null;
        foreach (var old in _groupDrafts.Keys.Where(id => state.Groups.All(g => g.Id != id)).ToArray())
            _groupDrafts.Remove(old);
        if (group != null && selectionChanged) SetContactView(false);
        _title.Text = group?.Name ?? contact?.Name ?? Loc.GetString("messenger-select-contact");
        _status.Text = group != null ? group.Members.Count.ToString() : contact == null ? "" : "●";
        _status.ToolTip = group != null ? Loc.GetString("messenger-group-member-count", ("count", group.Members.Count)) :
            contact == null ? null : Loc.GetString(contact.Available ? "messenger-available" : "messenger-unavailable");
        _status.FontColorOverride = Color.FromHex(contact?.Available == true ? "#76D6B5" : "#829099");
        _status.Visible = contact != null || group != null;
        _title.ToolTip = group?.Name ?? contact?.Name;
        _input.Editable = group != null || contact?.Available == true;
        _error.Text = state.Error == null ? "" : Loc.GetString(state.Error);
        _error.Visible = state.Error != null;
        if (contactsChanged)
            RenderContacts();
        if (changed)
        {
            _messages.DisposeAllChildren();
            _bubbles.Clear();
            if (state.Messages.Count == 0)
            {
                var empty = new RichTextLabel { Margin = new Thickness(8), HorizontalExpand = true };
                empty.SetMessage(FormattedMessage.FromUnformatted(Loc.GetString(contact == null && group == null ? "messenger-empty" : "messenger-no-messages")));
                _messages.AddChild(empty);
            }
            foreach (var message in state.Messages)
            {
                var row = new BoxContainer { HorizontalExpand = true };
                if (!message.Incoming)
                    row.AddChild(new Control { MinWidth = 20, HorizontalExpand = true });
                var bubble = new BoxContainer { Orientation = LayoutOrientation.Vertical, SeparationOverride = 3 };
                RichTextLabel? author = null;
                if (message.GroupId != null)
                {
                    author = WrappedName(message.PeerName, "MessengerMessageAuthor", Color.FromHex("#76D6B5"));
                    author.MaxWidth = 280;
                    bubble.AddChild(author);
                }
                var text = new RichTextLabel { MaxWidth = 280 };
                text.SetMessage(FormattedMessage.FromUnformatted(message.Text));
                bubble.AddChild(text);
                bubble.AddChild(new Label
                {
                    Text = $"{(int) message.Time.TotalHours:00}:{message.Time.Minutes:00}",
                    HorizontalAlignment = HAlignment.Right,
                    FontColorOverride = Color.FromHex("#ADC0B8"),
                });
                var messagePanel = Panel(message.Incoming ? "#2C3438" : "#24483F", bubble, 6);
                messagePanel.HorizontalExpand = false;
                messagePanel.MaxWidth = 296;
                row.AddChild(messagePanel);
                _bubbles.Add((messagePanel, text, author));
                if (message.Incoming)
                    row.AddChild(new Control { MinWidth = 20, HorizontalExpand = true });
                _messages.AddChild(row);
            }
            _scrollToEnd = followMessages;
            CompactText(_messages);
        }
        UpdateSend();
    }

    private void RenderContacts()
    {
        _contacts.DisposeAllChildren();
        if (_state == null)
            return;
        var search = _search.Text.Trim();
        if (!_showContacts)
            foreach (var group in _state.Groups.Where(g => g.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)))
                AddGroupContact(group);
        foreach (var contact in _state.Contacts.Where(c =>
                     (_showContacts ? c.Available : c.Preview.Length > 0 || c.Unread > 0) &&
                     c.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)))
        {
            var button = new MessengerContactButton { HorizontalExpand = true, Selected = contact.Address == _state.Selected };
            var body = new BoxContainer { Orientation = LayoutOrientation.Vertical, HorizontalExpand = true };
            var nameRow = new BoxContainer();
            nameRow.AddChild(new Label { Text = contact.Name, ClipText = true, HorizontalExpand = true, ToolTip = contact.Name });
            if (contact.Unread > 0)
                nameRow.AddChild(new Label { Text = contact.Unread > 99 ? "99+" : contact.Unread.ToString(), FontColorOverride = Color.FromHex("#76D6B5") });
            body.AddChild(nameRow);
            body.AddChild(new Label
            {
                Text = contact.Preview.Length > 0 ? contact.Preview : Loc.GetString(contact.Available ? "messenger-available" : "messenger-unavailable"),
                ClipText = true,
                FontColorOverride = Color.FromHex("#9AA6A7"),
            });
            var row = new BoxContainer { HorizontalExpand = true, SeparationOverride = 0 };
            row.AddChild(new PanelContainer
            {
                SetWidth = 3,
                PanelOverride = new StyleBoxFlat { BackgroundColor = Color.FromHex(contact.Available ? "#76D6B5" : "#68717B") },
            });
            body.Margin = new Thickness(5, 4);
            row.AddChild(body);
            button.AddChild(row);
            button.OnPressed += _ => OnMessage?.Invoke(new MessengerUiMessage(MessengerAction.Select, contact.Address));
            _contacts.AddChild(button);
        }
        if (_contacts.ChildCount == 0)
            _contacts.AddChild(new Label
            {
                Text = Loc.GetString(search.Length > 0 ? "messenger-no-results" : _showContacts ? "messenger-no-contacts" : "messenger-no-dialogs"),
                ClipText = true,
            });
        CompactText(_contacts);
    }

    private void UpdateSend()
    {
        _send.Disabled = !_input.Editable || string.IsNullOrWhiteSpace(_input.Text);
        _length.Text = $"{_input.Text.Length} / {MessengerUiMessage.MaxLength}";
    }

    private void Send()
    {
        if (_send.Disabled || _state == null || _state.Selected == null && _state.SelectedGroup == null)
            return;
        OnMessage?.Invoke(new MessengerUiMessage(MessengerAction.Send, _state.Selected, _input.Text, _state.SelectedGroup));
        // Keep the draft until the server confirms delivery.
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        var width = Math.Max(48, _scroll.Size.X - 40);
        foreach (var (panel, text, author) in _bubbles)
        {
            panel.MaxWidth = width + 16;
            text.MaxWidth = width;
            if (author != null) author.MaxWidth = width;
        }
        if (!_scrollToEnd)
            return;
        _scroll.VScrollTarget = float.MaxValue;
        _scrollToEnd = false;
    }
}
