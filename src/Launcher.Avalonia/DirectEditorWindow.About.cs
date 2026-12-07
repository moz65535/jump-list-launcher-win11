using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Launcher.AvaloniaApp;

internal sealed partial class DirectEditorWindow
{
    private async Task ShowAbout()
    {
        var assembly = typeof(DirectEditorWindow).Assembly;
        string? version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion.Split('+', 2)[0];
        using var iconStream = AssetLoader.Open(new Uri("avares://Launcher.Avalonia/Assets/ProductIcon.png"));
        using var icon = new Bitmap(iconStream);
        var info = new AboutInfo("JumpList Launcher", version ?? assembly.GetName().Version!.ToString(),
            "Avalonia / Windows x64", "Copyright © 2026 moz", icon,
            RepositoryUrl, "MIT License");

        await new AboutWindow(info, owner => OpenExternalLink(owner, "GitHub", info.Repository),
            owner => ShowDocument(owner, "LICENSE"), ShowNotices).ShowDialog(this);
    }

    private static async Task ShowDocument(Window owner, string relativePath)
    {
        string text;
        try
        {
            text = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, relativePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await new TextViewerWindow("文書を読み込めません", $"{relativePath}{Environment.NewLine}{ex.Message}")
                .ShowDialog(owner);
            return;
        }

        await new TextViewerWindow(relativePath, text).ShowDialog(owner);
    }

    private static async Task ShowNotices(Window owner)
    {
        const string notice = "THIRD-PARTY-NOTICES.txt";
        string[] documents;
        string? listError = null;
        try
        {
            documents = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "licenses"), "*",
                    SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(AppContext.BaseDirectory, path))
                .Order(StringComparer.OrdinalIgnoreCase).ToArray();
            if (documents.Length == 0) listError = "licenses フォルダーに個別文書がありません。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            documents = [];
            listError = $"licenses フォルダーを読み込めません。{Environment.NewLine}{ex.Message}";
        }

        var window = new Window
        {
            Title = "第三者ライセンス通知",
            Width = 600,
            Height = 440,
            MinWidth = 350,
            MinHeight = 260,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var list = new ListBox { ItemsSource = documents };
        var open = new Button { Content = "選択した原文を開く", IsEnabled = false };
        list.SelectionChanged += (_, _) => open.IsEnabled = list.SelectedItem is string;
        open.Click += async (_, _) =>
        {
            if (list.SelectedItem is string document) await ShowDocument(window, document);
        };

        var openNotice = new Button { Content = notice };
        openNotice.Click += async (_, _) => await ShowDocument(window, notice);
        var close = new Button { Content = "閉じる", IsCancel = true };
        close.Click += (_, _) => window.Close();
        var header = new StackPanel
        {
            Spacing = 8,
            Children = { openNotice, new TextBlock { Text = listError ?? "個別ライセンス原文", TextWrapping = Avalonia.Media.TextWrapping.Wrap } }
        };
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { open, close }
        };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        window.Content = new DockPanel { Margin = new Thickness(16), Children = { header, footer, list } };
        await window.ShowDialog(owner);
    }
}
