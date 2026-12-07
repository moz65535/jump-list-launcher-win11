using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Launcher.AvaloniaApp;

internal sealed partial class DirectEditorWindow
{
    private static readonly Uri RepositoryUrl = new("https://github.com/moz65535/jump-list-launcher-win11");
    private static readonly Uri UserGuideUrl = new(RepositoryUrl.AbsoluteUri + "/blob/master/docs/USER-GUIDE.md");
    private static readonly Uri IssuesUrl = new(RepositoryUrl.AbsoluteUri + "/issues");
    private static readonly KeyGesture UserGuideGesture = new(Key.F1);

    private Menu CreateToolbarMenu()
    {
        var tools = new MenuItem { Header = "ツール" };
        tools.Items.Add(MenuAction("設定", Preferences, !loadFailed));
        if (slotSettings is not null)
            tools.Items.Add(MenuAction("登録可能件数の測定", () => OpenSlotSettings(this), !loadFailed));
        tools.Items.Add(MenuAction("診断", Diagnostics));

        var guide = MenuAction("ユーザーガイド", OpenUserGuide);
        guide.InputGesture = UserGuideGesture;
        var help = new MenuItem
        {
            Header = "ヘルプ",
            Items =
            {
                guide,
                MenuAction("GitHub", () => OpenExternalLink(this, "GitHub", RepositoryUrl)),
                MenuAction("不具合報告", () => OpenExternalLink(this, "不具合報告", IssuesUrl)),
                new Separator(),
                MenuAction("バージョン情報", ShowAbout)
            }
        };
        AddHandler(KeyDownEvent, async (_, e) =>
        {
            if (!UserGuideGesture.Matches(e)) return;
            e.Handled = true;
            await OpenUserGuide();
        }, RoutingStrategies.Tunnel);
        return new Menu { Margin = new Thickness(0, 0, 5, 5), Items = { tools, help } };
    }

    private static MenuItem MenuAction(string title, Func<Task> action, bool enabled = true)
    {
        var item = new MenuItem { Header = title, IsEnabled = enabled };
        item.Click += async (_, _) => await action();
        return item;
    }

    private Task OpenUserGuide() => OpenExternalLink(this, "ユーザーガイド", UserGuideUrl);

    private static async Task OpenExternalLink(Window owner, string title, Uri url)
    {
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            await new TextViewerWindow($"{title} を開けません", $"{url}{Environment.NewLine}{ex.Message}")
                .ShowDialog(owner);
        }
    }
}
