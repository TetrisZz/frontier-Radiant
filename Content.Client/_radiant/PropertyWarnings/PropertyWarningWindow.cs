using Content.Client.UserInterface.Controls;
using Content.Shared._radiant.PropertyWarnings;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Utility;

namespace Content.Client._radiant.PropertyWarnings;

public sealed class PropertyWarningWindow : FancyWindow
{
    private bool _canClose;
    public event Action? OnConfirmed;
    public Guid NoticeId { get; }

    public PropertyWarningWindow(PropertyWarningEvent notice)
    {
        NoticeId = notice.Id;
        Title = Loc.GetString(notice.Title);
        SetWidth = 560;
        SetHeight = 430;
        MinWidth = 400;
        MinHeight = 300;
        CloseButton.Visible = false;
        var column = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 12, Margin = new Thickness(14) };
        var scroll = new ScrollContainer { VerticalExpand = true, HScrollEnabled = false };
        var body = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 12 };
        if (!string.IsNullOrWhiteSpace(notice.PointName))
        {
            var name = new RichTextLabel();
            name.SetMessage(FormattedMessage.FromUnformatted(notice.PointName));
            body.AddChild(name);
        }
        var message = new RichTextLabel { Name = "WarningText" };
        message.SetMessage(FormattedMessage.FromMarkupPermissive(Loc.GetString(notice.Message)));
        body.AddChild(message);
        scroll.AddChild(body);
        column.AddChild(scroll);
        var agree = new Button { Text = Loc.GetString("property-warning-agree"), Name = "AgreeButton" };
        agree.OnPressed += _ => Confirm();
        column.AddChild(agree);
        ContentsContainer.AddChild(column);
    }

    public void Confirm()
    {
        if (_canClose)
            return;
        OnConfirmed?.Invoke();
        ForceClose();
    }

    public void ForceClose()
    {
        _canClose = true;
        Close();
    }

    public override void Close()
    {
        if (_canClose)
            base.Close();
    }
}
