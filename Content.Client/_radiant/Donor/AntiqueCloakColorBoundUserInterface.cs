using Content.Client.UserInterface.Controls;
using Content.Shared._radiant.Donor;
using Robust.Client.GameObjects;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Localization;

namespace Content.Client._radiant.Donor;

public sealed class AntiqueCloakColorBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private AntiqueCloakColorWindow? _window;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<AntiqueCloakColorWindow>();
        _window.SaveColors += colors => SendMessage(new AntiqueCloakColorMessage(colors));

        if (EntMan.TryGetComponent<AntiqueCloakColorComponent>(Owner, out var cloak))
        {
            _window.Title = Loc.GetString(cloak.RecolorText);
            _window.UpdatePalette(cloak.Colors, cloak.Channels);
        }
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is AntiqueCloakColorUiState palette)
            _window?.UpdatePalette(palette.Colors, palette.Channels);
    }
}

public sealed class AntiqueCloakColorWindow : FancyWindow
{
    private readonly BoxContainer _channels = new() { SeparationOverride = 4 };
    private readonly ColorSelectorSliders _selector = new()
    {
        HorizontalExpand = true,
        SelectorType = ColorSelectorSliders.ColorSelectorType.Hsv,
        IsAlphaVisible = false,
    };
    private readonly Button _apply = new() { Text = Loc.GetString("antique-cloak-apply"), Disabled = true };
    private readonly Button _reset = new() { Text = Loc.GetString("antique-cloak-reset"), Disabled = true };
    private Color[] _colors = [];
    private int _selected;
    private bool _changingChannel;

    public event Action<Color[]?>? SaveColors;

    public AntiqueCloakColorWindow()
    {
        Title = Loc.GetString("antique-cloak-recolor");
        SetSize = new(370, 260);
        var contents = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 8,
            Margin = new Thickness(8),
        };
        ContentsContainer.AddChild(contents);
        contents.AddChild(_channels);
        contents.AddChild(_selector);
        var buttons = new BoxContainer { SeparationOverride = 6 };
        contents.AddChild(buttons);
        buttons.AddChild(_apply);
        buttons.AddChild(_reset);

        _selector.OnColorChanged += color =>
        {
            if (!_changingChannel && _selected < _colors.Length)
                _colors[_selected] = color;
        };
        _apply.OnPressed += _ => SaveColors?.Invoke((Color[])_colors.Clone());
        _reset.OnPressed += _ => SaveColors?.Invoke(null);
    }

    public void UpdatePalette(Color[] colors, LocId[] channels)
    {
        if (colors.Length == 0 || colors.Length != channels.Length)
            return;

        _colors = (Color[])colors.Clone();
        _selected = Math.Min(_selected, _colors.Length - 1);

        if (_channels.ChildCount == 0)
        {
            var selection = new ButtonGroup();
            for (var i = 0; i < channels.Length; i++)
            {
                var index = i;
                var button = new Button
                {
                    Group = selection,
                    HorizontalExpand = true,
                    MinHeight = 28,
                    Text = Loc.GetString(channels[i]),
                    Pressed = i == _selected,
                };
                button.OnPressed += _ => SelectChannel(index);
                _channels.AddChild(button);
            }
        }

        _apply.Disabled = _reset.Disabled = false;
        SelectChannel(_selected);
    }

    private void SelectChannel(int index)
    {
        _changingChannel = true;
        _selected = index;
        _selector.Color = _colors[index];
        _changingChannel = false;
    }
}
