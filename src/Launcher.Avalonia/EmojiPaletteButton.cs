using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace Launcher.AvaloniaApp;

internal static class EmojiPaletteButton
{
    // Returns a small button that opens the palette for `box` and inserts the chosen entry.
    internal static Button Create(TextBox box, IReadOnlyList<string> palette)
    {
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        var button = new Button
        {
            Content = "😀", Focusable = false, Flyout = flyout, VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(button, "絵文字・記号パレット");
        global::Avalonia.Automation.AutomationProperties.SetName(button, "絵文字・記号パレット");

        flyout.Opening += (_, _) =>
        {
            // Opening the flyout can move focus away; remember the selection first.
            int start = box.SelectionStart, end = box.SelectionEnd;
            flyout.Content = BuildContent(palette, item =>
            {
                var (text, caret) = EmojiPalette.Insert(box.Text, start, end, item);
                box.Text = text;
                box.CaretIndex = caret;
                box.SelectionStart = box.SelectionEnd = caret;
                flyout.Hide();
                box.Focus();
            });
        };
        return button;
    }

    private static Control BuildContent(IReadOnlyList<string> palette, Action<string> choose)
    {
        // The guide sits outside the ScrollViewer so it stays visible while scrolling and when the palette is empty.
        var guide = new TextBlock
        {
            Text = Guide, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, 8, 4, 0)
        };
        const int entrySize = 40;
        const int gridWidth = 8 * entrySize;
        const int fluentScrollBarWidth = 16;
        var panel = new StackPanel { Width = palette.Count == 0 ? gridWidth : gridWidth + fluentScrollBarWidth };
        if (palette.Count == 0)
        {
            panel.Children.Add(new TextBlock { Text = "パレットが空です。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0) });
            panel.Children.Add(guide);
            return panel;
        }
        var wrap = new WrapPanel { Width = gridWidth, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (string item in palette)
        {
            var entry = new Button
            {
                Content = new TextBlock { Text = item, FontSize = 18, TextAlignment = TextAlignment.Center },
                Width = entrySize, Height = entrySize, Padding = new Thickness(0), Focusable = false,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(entry, item);
            entry.Click += (_, _) => choose(item);
            wrap.Children.Add(entry);
        }
        panel.Children.Add(new ScrollViewer
        {
            MaxHeight = 240, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            // Fluent gives the vertical scrollbar its own column when auto-hide is disabled.
            AllowAutoHide = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = wrap
        });
        panel.Children.Add(guide);
        return panel;
    }

    internal const string Guide =
        "その他の絵文字・記号は Windows キー + . で入力できます。\nこのパレットは設定画面で編集できます。";
}
