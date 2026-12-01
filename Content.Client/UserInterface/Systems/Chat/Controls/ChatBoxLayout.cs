using System.Numerics;
using Robust.Client.UserInterface.Controls;

namespace Content.Client.UserInterface.Systems.Chat.Controls;

/// <summary>Reserve the composer's full height before measuring a potentially full chat log.</summary>
public sealed class ChatBoxLayout : BoxContainer
{
    private float? _layoutWidth;

    protected override Vector2 MeasureOverride(Vector2 availableSize)
    {
        // Anchored containers can measure us with the entire screen width before arranging
        // the much narrower chat. Wrap against the width the player actually sees.
        availableSize.X = Math.Min(availableSize.X, _layoutWidth ?? availableSize.X);
        var composer = Children[1];
        var history = Children[0];
        composer.Measure(new Vector2(availableSize.X, float.PositiveInfinity));
        var separation = SeparationOverride ?? 4;
        history.Measure(new Vector2(availableSize.X, Math.Max(0, availableSize.Y - composer.DesiredSize.Y - separation)));
        return new Vector2(Math.Max(composer.DesiredSize.X, history.DesiredSize.X),
            composer.DesiredSize.Y + history.DesiredSize.Y + separation);
    }

    protected override Vector2 ArrangeOverride(Vector2 finalSize)
    {
        if (_layoutWidth != finalSize.X)
        {
            _layoutWidth = finalSize.X;
            InvalidateMeasure();
        }
        // Reserve the editor first even when the log fills the entire chat or the window is clamped.
        var composer = Children[1];
        var composerHeight = Math.Min(composer.DesiredSize.Y, finalSize.Y);
        var composerTop = finalSize.Y - composerHeight;
        Children[0].Arrange(UIBox2.FromDimensions(Vector2.Zero,
            new Vector2(finalSize.X, Math.Max(0, composerTop - (SeparationOverride ?? 4)))));
        composer.Arrange(UIBox2.FromDimensions(new Vector2(0, composerTop),
            new Vector2(finalSize.X, composerHeight)));
        return finalSize;
    }
}

/// <summary>Measure both buttons before giving the editor its actual remaining width.</summary>
public sealed class ChatInputLayout : BoxContainer
{
    protected override Vector2 MeasureOverride(Vector2 availableSize)
    {
        var selector = Children[0];
        var editor = Children[1];
        var filter = Children[2];
        selector.Measure(availableSize);
        filter.Measure(availableSize);
        var spacing = (SeparationOverride ?? 4) * 2;
        var buttonsWidth = selector.DesiredSize.X + filter.DesiredSize.X + spacing;
        editor.Measure(new Vector2(Math.Max(0, availableSize.X - buttonsWidth), availableSize.Y));
        return new Vector2(buttonsWidth + editor.DesiredSize.X,
            Math.Max(editor.DesiredSize.Y, Math.Max(selector.DesiredSize.Y, filter.DesiredSize.Y)));
    }
}
