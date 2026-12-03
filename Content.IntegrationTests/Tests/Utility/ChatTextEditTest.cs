using System.Numerics;
using System.Reflection;
using System.Linq;
using System.Text;
using Moq;
using Content.Client.UserInterface.Systems.Chat.Controls;
using Content.Client.UserInterface.Systems.Chat.Widgets;
using Content.Client.Stylesheets;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests.Utility;

public sealed class ChatTextEditTest
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task FullChatReservesInputSpaceInBothLayouts(bool floating)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Fresh = true, Destructive = true });
        try
        {
            await pair.Client.WaitAssertion(() =>
            {
                using var parent = new LayoutContainer { MinSize = new Vector2(1200, 900) };
                var ui = pair.Client.ResolveDependency<IUserInterfaceManager>();
                ui.RootControl.AddChild(parent);
                ChatBox chat = floating ? new ResizableChatBox() : new ChatBox();
                var font = new MeasuredFont();
                var theme = new StyleNano(pair.Client.ResolveDependency<IResourceCache>()).Stylesheet;
                chat.Stylesheet = new Stylesheet(theme.Rules.Select(rule => new StyleRule(rule.Selector,
                    rule.Properties.Select(property => property.Value is Font
                        ? new StyleProperty(property.Name, font) : property).ToArray()))
                    .Append((StyleRule)StylesheetHelpers.Element().Prop("font", font)).ToArray());
                parent.AddChild(chat);
                LayoutContainer.SetAnchorPreset(chat, LayoutContainer.LayoutPreset.TopRight);
                LayoutContainer.SetMarginLeft(chat, -500);
                LayoutContainer.SetMarginRight(chat, -10);
                LayoutContainer.SetMarginBottom(chat, floating ? 280 : 650);
                for (var i = 0; i < 50; i++)
                    chat.AddLine("История сообщений — длинная строка для заполнения всего окна чата.", Color.White);
                Layout();
                if (floating)
                {
                    Assert.That(chat.GetValue<float>(LayoutContainer.MarginBottomProperty), Is.EqualTo(280),
                        "Initial layout must preserve restored chat margins.");
                    Assert.That(chat.GetValue<float>(LayoutContainer.MarginLeftProperty), Is.EqualTo(-500));
                }
                var bottom = chat.Rect.Bottom;
                var inputTop = chat.ChatInput.GlobalPosition.Y;
                var history = (OutputPanel)chat.ChatInput.Parent!.Children[0];
                var historyHeight = history.Size.Y;
                var initialInputHeight = chat.ChatInput.Size.Y;
                Assert.That(initialInputHeight, Is.LessThanOrEqualTo(50), "Empty input must remain compact.");
                Assert.That(chat.ChatInput.ChannelSelector.VerticalAlignment, Is.EqualTo(Control.VAlignment.Top));
                Assert.That(chat.ChatInput.FilterButton.VerticalAlignment, Is.EqualTo(Control.VAlignment.Top));
                CheckShortcutFocus();
                var editor = chat.ChatInput.Input.Editor;
                var pointer = new ScreenCoordinates(editor.GlobalPixelPosition + new Vector2(8, 8), ui.RootControl.Window.Id);
                Assert.That(ui.MouseGetControl(pointer), Is.SameAs(editor), "Clicking the field must reach the text editor.");
                ui.GetType().GetMethod("HandleCanFocusDown")!.Invoke(ui, new object?[] { pointer, null });
                Assert.That(ui.KeyboardFocused, Is.SameAs(editor));
                chat.ChatInput.Input.GrabKeyboardFocus();
                typeof(TextEdit).GetMethod("TextEntered", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(chat.ChatInput.Input.Editor, new object[]
                    {
                        new GUITextEnteredEventArgs(chat.ChatInput.Input.Editor, new TextEnteredEventArgs(new string('я', 1000)))
                    });
                Layout();
                Assert.That(chat.ChatInput.Size.Y, Is.GreaterThan(initialInputHeight));
                Assert.That(chat.ChatInput.Size.Y, Is.GreaterThanOrEqualTo(
                        chat.ChatInput.DesiredSize.Y - chat.ChatInput.Margin.SumVertical - 0.1f),
                    "Full history must not clip the composer to the remaining vertical space.");
                var nativeLines = (int)typeof(TextEdit).GetMethod("GetLineCount", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(editor, null)!;
                var measuredLines = typeof(ChatTextEdit).GetField("_lineCount", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(chat.ChatInput.Input);
                var measure = chat.ChatInput.Input.Children.OfType<RichTextLabel>().Single();
                editor.TryGetStyleProperty<Font>("font", out var editorFont);
                measure.TryGetStyleProperty<Font>("font", out var labelFont);
                Assert.That(editor.Size.Y, Is.EqualTo(Math.Min(nativeLines, 16) * font.GetLineHeight(editor.UIScale) / editor.UIScale + 4).Within(1),
                    $"Native lines: {nativeLines}; measured: {measuredLines}; editor: {editor.Size}; text: {chat.ChatInput.Input.Text.Length}; scale: {editor.UIScale}; label: {measure.DesiredSize}, scale: {measure.UIScale}, line scale: {measure.LineHeightScale}; same font: {ReferenceEquals(editorFont, labelFont)}; editor font: {editorFont?.GetType().Name}; label font: {labelFont?.GetType().Name}.");
                if (floating)
                {
                    Assert.That(chat.Rect.Bottom, Is.GreaterThan(bottom), "The bottom edge must move down.");
                    Assert.That(chat.ChatInput.GlobalPosition.Y, Is.EqualTo(inputTop).Within(1),
                        "The input must extend down, not move upward into the history.");
                    Assert.That(history.Size.Y, Is.EqualTo(historyHeight).Within(1));
                    Vector2? savedSize = null;
                    ((ResizableChatBox)chat).OnChatResizeFinish += size => savedSize = size;
                    var click = new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick, BoundKeyState.Down,
                        pointer, default, new Vector2(chat.Size.X - 1, chat.Size.Y - 1), chat.PixelSize - Vector2.One);
                    typeof(ResizableChatBox).GetMethod("KeyBindDown", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(chat, [click]);
                    typeof(ResizableChatBox).GetMethod("KeyBindUp", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(chat, [click]);
                    Assert.That(savedSize.HasValue, Is.True);
                    Assert.That(savedSize!.Value.X, Is.EqualTo(280).Within(1), "Temporary composer growth must not become the saved window height.");
                    Assert.That(savedSize.Value.Y, Is.EqualTo(-500).Within(1));
                }
                else
                {
                    Assert.That(chat.Rect.Bottom, Is.EqualTo(bottom).Within(1));
                    Assert.That(history.Size.Y, Is.LessThan(historyHeight), "Sidebar input must fit inside the sidebar.");
                }
                LayoutContainer.SetMarginLeft(chat, -1000);
                Layout();
                var widerLines = (int)typeof(TextEdit).GetMethod("GetLineCount", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(editor, null)!;
                Assert.That(widerLines, Is.LessThan(nativeLines), "Widening the chat must recompute real wrapping.");
                Assert.That(editor.Size.Y, Is.EqualTo(Math.Min(widerLines, 16) * font.GetLineHeight(editor.UIScale) / editor.UIScale + 4).Within(1));
                LayoutContainer.SetMarginLeft(chat, -500);
                Layout();
                chat.ChatInput.Input.Clear();
                Layout();
                Assert.That(chat.Rect.Bottom, Is.EqualTo(bottom).Within(1));
                Assert.That(chat.ChatInput.Size.Y, Is.EqualTo(initialInputHeight).Within(1));

                void CheckShortcutFocus()
                {
                    var windowField = typeof(WindowRoot).GetField("<Window>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    var original = ui.RootControl.Window;
                    var window = new Mock<IClydeWindow>();
                    window.SetupGet(value => value.Id).Returns(original.Id);
                    window.SetupGet(value => value.RenderTarget).Returns(original.RenderTarget);
                    window.SetupGet(value => value.Size).Returns(original.Size);
                    window.SetupGet(value => value.ContentScale).Returns(original.ContentScale);
                    var acceptingText = false;
                    window.Setup(value => value.TextInputStart()).Callback(() => acceptingText = true);
                    window.Setup(value => value.TextInputStop()).Callback(() => acceptingText = false);
                    ui.ReleaseKeyboardFocus();
                    windowField.SetValue(ui.RootControl, window.Object);
                    try
                    {
                        for (var attempt = 0; attempt < 2; attempt++)
                        {
                            chat.Focus(); // The actual FocusChat / T path, without a mouse click.
                            Assert.That(ui.KeyboardFocused, Is.SameAs(chat.ChatInput.Input.Editor));
                            Type("t");
                            Assert.That(chat.ChatInput.Input.Text, Is.Empty, "The opening key must not become message text.");
                            Layout();
                            Assert.That(acceptingText, Is.True, "The native window must accept text after shortcut focus.");
                            Type("Текст после T");
                            Assert.That(chat.ChatInput.Input.Text, Is.EqualTo("Текст после T"));
                            chat.ChatInput.Input.Clear();
                            chat.ChatInput.Input.ReleaseKeyboardFocus();
                            Assert.That(acceptingText, Is.False);
                        }
                        chat.Focus();
                        chat.ChatInput.Input.ReleaseKeyboardFocus();
                        Layout();
                        Assert.That(acceptingText, Is.False, "Closing chat before the next frame must not restart native input.");
                    }
                    finally
                    {
                        ui.ReleaseKeyboardFocus();
                        windowField.SetValue(ui.RootControl, original);
                    }

                    void Type(string text)
                    {
                        // OS text events are emitted only after TextInputStart, unlike direct editor events.
                        if (!acceptingText)
                            return;
                        typeof(TextEdit).GetMethod("TextEntered", BindingFlags.Instance | BindingFlags.NonPublic)!
                            .Invoke(chat.ChatInput.Input.Editor, new object[]
                            {
                                new GUITextEnteredEventArgs(chat.ChatInput.Input.Editor, new TextEnteredEventArgs(text))
                            });
                    }
                }

                void Layout()
                {
                    for (var frame = 0; frame < 4; frame++)
                    {
                        ui.GetType().GetMethod("FrameUpdate")!
                            .Invoke(ui, new object[] { new FrameEventArgs(0) });
                    }
                }
            });
        }
        finally { await pair.CleanReturnAsync(); }
    }

    [Test]
    public async Task ChatWrapsLongWordsGrowsWithinLimitAndPreservesSubmissionHistoryAndFocus()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Fresh = true, Destructive = true });
        try
        {
            await pair.Client.WaitAssertion(() =>
            {
                using var input = new ChatTextEdit();
                input.Editor.Stylesheet = new Stylesheet([StylesheetHelpers.Element<TextEdit>().Prop("font", new MeasuredFont())]);
                var root = pair.Client.ResolveDependency<IUserInterfaceManager>().RootControl;
                root.AddChild(input);
                var submitted = 0;
                input.OnTextEntered += () => submitted++;
                input.PlaceHolder = "Т чтобы говорить, Tab для переключения каналов.";
                Layout(240);
                var getLines = typeof(TextEdit).GetMethod("GetLineCount", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var scrollBar = input.Editor.Children.OfType<VScrollBar>().Single();
                Assert.That((int)getLines.Invoke(input.Editor, null)!, Is.EqualTo(1), "The hint must not wrap.");
                Assert.That(Robust.Shared.Utility.Rope.Collapse(input.Editor.Placeholder!), Does.EndWith("…"));
                Assert.That(scrollBar.Visible, Is.False);
                Assert.That(input.DesiredSize.Y, Is.EqualTo(input.SingleLineHeight).Within(1));
                input.SetText("Привет");
                Layout(240);
                var singleHeight = input.DesiredSize.Y;
                var lineHeight = new MeasuredFont().GetLineHeight(input.UIScale) / input.UIScale;
                foreach (var lines in Enumerable.Range(1, 18).Concat(Enumerable.Range(1, 18).Reverse()))
                {
                    input.SetText(string.Join("\n", Enumerable.Repeat("Строка", lines)));
                    Layout(240);
                    Assert.That(input.DesiredSize.Y, Is.EqualTo(Math.Min(lines, 16) * lineHeight + 12).Within(1),
                        $"{lines} lines must fit exactly while keeping the existing height limit.");
                }
                var longWord = new string('я', 200);
                input.SetText(longWord);
                Layout(240);
                Assert.That(input.DesiredSize.Y, Is.GreaterThan(singleHeight));
                var wrappedLines = (int)getLines.Invoke(input.Editor, null)!;
                Assert.That(wrappedLines, Is.GreaterThan(1));
                Assert.That(input.DesiredSize.Y, Is.EqualTo(Math.Min(wrappedLines, 16) * lineHeight + 12).Within(1));
                var narrowHeight = input.DesiredSize.Y;
                Layout(1200);
                Assert.That(input.DesiredSize.Y, Is.LessThan(narrowHeight), "Widening chat must recompute wrapping.");
                input.SetText(new string('я', 2000));
                Layout(240);
                Assert.That(input.DesiredSize.Y, Is.EqualTo(16 * lineHeight + 12).Within(1));
                Assert.That(input.Text, Has.Length.EqualTo(2000), "Visual wrapping must preserve the message.");
                Assert.That(scrollBar.Visible, Is.True);

                input.SetText("Первая строка\nВторая строка\nТретья строка");
                input.Measure(new Vector2(240, 500));
                input.Arrange(UIBox2.FromDimensions(Vector2.Zero, new Vector2(240, 30)));
                Assert.That(scrollBar.Visible, Is.True, "A clamped viewport must still allow access to the hidden lines.");
                Assert.That(scrollBar.MaxValue, Is.GreaterThan(scrollBar.Page));

                input.SetText(longWord);
                input.GrabKeyboardFocus();
                Assert.That(input.Editor.HasKeyboardFocus(), Is.True);
                input.IgnoreNext = true;
                input.CursorPosition = input.Text.Length;
                typeof(TextEdit).GetMethod("TextEntered", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(input.Editor, new object[] { new GUITextEnteredEventArgs(input.Editor, new TextEnteredEventArgs("t")) });
                Assert.That(input.Text, Is.EqualTo(longWord), "The key opening chat must not become message text.");
                Assert.That(input.CursorPosition, Is.EqualTo(longWord.Length));
                typeof(ChatTextEdit).GetMethod("FrameUpdate", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(input, new object[] { new FrameEventArgs(0) });
                Assert.That(input.Editor.Editable, Is.True);
                Press(EngineKeyFunctions.TextSubmit);
                Assert.That(submitted, Is.EqualTo(1));
                Assert.That(input.Text, Is.EqualTo(longWord), "Enter must submit without inserting a newline.");
                input.SetText("Черновик");
                Press(EngineKeyFunctions.TextHistoryPrev);
                Assert.That(input.Text, Is.EqualTo(longWord));
                Press(EngineKeyFunctions.TextHistoryNext);
                Assert.That(input.Text, Is.EqualTo("Черновик"));
                var draft = "Первая строка\nВторая строка\nТретья строка";
                input.SetText(draft);
                Layout(240);
                input.CursorPosition = draft.Length;
                Press(EngineKeyFunctions.TextCursorUp);
                Assert.That(input.Text, Is.EqualTo(longWord), "Physical Up must recall history even when the draft wraps.");
                Assert.That(input.CursorPosition, Is.EqualTo(longWord.Length));
                Press(EngineKeyFunctions.TextCursorUp);
                Assert.That(input.Text, Is.EqualTo(longWord), "Up at the oldest entry must not change it.");
                Press(EngineKeyFunctions.TextCursorDown);
                Assert.That(input.Text, Is.EqualTo(draft), "Down past the latest entry must restore the unsent draft.");
                Assert.That(input.CursorPosition, Is.EqualTo(draft.Length));
                Press(EngineKeyFunctions.TextCursorDown);
                Assert.That(input.Text, Is.EqualTo(draft));

                input.SetText("Сообщение один");
                Press(EngineKeyFunctions.TextSubmit);
                input.SetText("Сообщение два");
                Press(EngineKeyFunctions.TextSubmit);
                input.SetText(draft);
                Press(EngineKeyFunctions.TextCursorUp);
                Assert.That(input.Text, Is.EqualTo("Сообщение два"));
                Press(EngineKeyFunctions.TextCursorUp);
                Assert.That(input.Text, Is.EqualTo("Сообщение один"));
                Press(EngineKeyFunctions.TextCursorDown);
                Assert.That(input.Text, Is.EqualTo("Сообщение два"));
                Press(EngineKeyFunctions.TextCursorDown);
                Assert.That(input.Text, Is.EqualTo(draft));

                input.CursorPosition = draft.Length / 2;
                Press(EngineKeyFunctions.TextCursorBegin);
                Assert.That(input.CursorPosition, Is.Zero, "Home addresses the whole message, not its visual line.");
                Press(EngineKeyFunctions.TextCursorEnd);
                Assert.That(input.CursorPosition, Is.EqualTo(draft.Length));
                Press(EngineKeyFunctions.TextCursorSelectBegin);
                Assert.That(input.CursorPosition, Is.Zero);
                Assert.That(input.SelectionStart, Is.EqualTo(draft.Length));
                Press(EngineKeyFunctions.TextCursorBegin);
                Press(EngineKeyFunctions.TextCursorSelectEnd);
                Assert.That(input.Editor.SelectionLength, Is.EqualTo(draft.Length));
                Press(EngineKeyFunctions.TextBackspace);
                Assert.That(input.Text, Is.Empty);

                foreach (var word in new[] { "второе", "𐐀слово", "..." })
                {
                    input.SetText("первое " + word);
                    input.CursorPosition = input.Text.Length;
                    Press(EngineKeyFunctions.TextWordBackspace);
                    Assert.That(input.Text, Is.EqualTo("первое "), "Ctrl+Backspace must delete a word at the end of the message.");
                    Press(EngineKeyFunctions.TextWordBackspace);
                    Assert.That(input.Text, Is.Empty);
                }
                input.SetText("первое второе");
                input.CursorPosition = 0;
                Press(EngineKeyFunctions.TextWordDelete);
                Assert.That(input.Text, Is.EqualTo(" второе"));
                Press(EngineKeyFunctions.TextCursorRight);
                Assert.That(input.CursorPosition, Is.EqualTo(1));
                Press(EngineKeyFunctions.TextCursorLeft);
                Assert.That(input.CursorPosition, Is.Zero);

                var longHistory = new string('я', 2000);
                input.SetText(longHistory);
                Press(EngineKeyFunctions.TextSubmit);
                input.Clear();
                Layout(240);
                Press(EngineKeyFunctions.TextCursorUp);
                Layout(240);
                Assert.That(input.Text, Is.EqualTo(longHistory));
                Assert.That(scrollBar.Value, Is.GreaterThan(0), "Recalling a long message must reveal its end and caret.");
                Press(EngineKeyFunctions.TextCursorBegin);
                Layout(240);
                Assert.That(scrollBar.Value, Is.Zero);
                Press(EngineKeyFunctions.TextCursorEnd);
                Layout(240);
                Assert.That(scrollBar.Value, Is.GreaterThan(0));
                var glyphWidth = new MeasuredFont().GetCharMetrics(new Rune('а'), input.UIScale)!.Value.Advance / input.UIScale;
                CheckDoubleClick("первое второе", new Vector2(9 * glyphWidth, 3), "второе");
                CheckDoubleClick("первое\nвторое", new Vector2(2 * glyphWidth, lineHeight + 3), "второе");
                CheckDoubleClick("𐐀слово хвост", new Vector2(2 * glyphWidth, 3), "𐐀слово");
                CheckDoubleClick("кофе\u0301 рядом", new Vector2(2 * glyphWidth, 3), "кофе\u0301");
                input.ReleaseKeyboardFocus();
                Assert.That(input.Editor.HasKeyboardFocus(), Is.False);
                input.Clear();
                Layout(240);
                Assert.That(scrollBar.Visible, Is.False);
                Assert.That(input.DesiredSize.Y, Is.EqualTo(singleHeight).Within(1));
                Assert.That(input.CursorPosition, Is.Zero);
                Assert.That(input.SelectionStart, Is.Zero);

                void CheckDoubleClick(string text, Vector2 position, string word)
                {
                    input.SetText(text);
                    Layout(240);
                    Click();
                    Assert.That(input.SelectionStart, Is.EqualTo(input.CursorPosition), "A single click must only move the caret.");
                    Click();
                    var start = Math.Min(input.CursorPosition, input.SelectionStart);
                    var length = Math.Abs(input.CursorPosition - input.SelectionStart);
                    Assert.That(input.Text.Substring(start, length), Is.EqualTo(word));
                    typeof(TextEdit).GetMethod("TextEntered", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(input.Editor, new object[] { new GUITextEnteredEventArgs(input.Editor, new TextEnteredEventArgs("замена")) });
                    Assert.That(input.Text, Is.EqualTo(text.Replace(word, "замена")), "Typing must replace the selected word.");

                    void Click()
                    {
                        foreach (var state in new[] { BoundKeyState.Down, BoundKeyState.Up })
                        {
                            var pointer = new ScreenCoordinates(input.Editor.GlobalPixelPosition + position * input.UIScale, root.Window.Id);
                            var args = new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick, state, pointer,
                                false, position, position * input.UIScale);
                            typeof(TextEdit).GetMethod(state == BoundKeyState.Down ? "KeyBindDown" : "KeyBindUp",
                                    BindingFlags.Instance | BindingFlags.NonPublic)!
                                .Invoke(input.Editor, new object[] { args });
                        }
                    }
                }

                void Layout(float width)
                {
                    input.Measure(new Vector2(width, 500));
                    input.Arrange(UIBox2.FromDimensions(Vector2.Zero, new Vector2(width, input.DesiredSize.Y)));
                }
                void Press(BoundKeyFunction function)
                {
                    var args = new GUIBoundKeyEventArgs(function, BoundKeyState.Down, new ScreenCoordinates(),
                        false, Vector2.Zero, Vector2.Zero);
                    typeof(TextEdit).GetMethod("KeyBindDown", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(input.Editor, new object[] { args });
                    Assert.That(args.Handled, Is.True);
                }
            });
        }
        finally { await pair.CleanReturnAsync(); }
    }

    // Headless clients deliberately use fonts with zero metrics. Give layout deterministic glyph sizes.
    private sealed class MeasuredFont : Font
    {
        public override int GetAscent(float scale) => (int)(12 * scale);
        public override int GetHeight(float scale) => (int)(16 * scale);
        public override int GetDescent(float scale) => (int)(4 * scale);
        public override int GetLineHeight(float scale) => (int)(18 * scale);
        public override float DrawChar(DrawingHandleBase handle, Rune rune, Vector2 baseline, float scale, Color color, bool fallback = true)
            => 8 * scale;
        public override CharMetrics? GetCharMetrics(Rune rune, float scale, bool fallback = true)
            => new CharMetrics(0, GetAscent(scale), (int)(8 * scale), (int)(8 * scale), GetHeight(scale));
    }
}
