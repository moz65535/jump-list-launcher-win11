using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace Launcher.AvaloniaApp;

internal sealed class TextViewerWindow : Window
{
    internal TextViewerWindow(string title, string text)
    {
        Title = title;
        Width = 790;
        Height = 540;
        MinWidth = 360;
        MinHeight = 240;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var body = new ReadOnlyTextBox
        {
            Text = text,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas, monospace")
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(body, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(body, ScrollBarVisibility.Auto);
        var close = new Button
        {
            Content = "閉じる",
            IsCancel = true,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Bottom);
        Content = new DockPanel { Margin = new Thickness(16), Children = { close, body } };
    }

    private sealed class ReadOnlyTextBox : TextBox
    {
        protected override Type StyleKeyOverride => typeof(TextBox);
        protected override AutomationPeer OnCreateAutomationPeer() => new ReadOnlyTextBoxPeer(this);
    }

    private sealed class ReadOnlyTextBoxPeer(TextBox owner) : TextBoxAutomationPeer(owner), IValueProvider
    {
        // Keep the standard text automation while rejecting writes through UI Automation.
        void IValueProvider.SetValue(string? value) => throw new InvalidOperationException("The text is read-only.");
    }
}
