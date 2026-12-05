using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Launcher.AvaloniaApp;

internal static class DirectLaunchFeedback
{
    internal const string Unresolved = "発行済みの起動項目を確認できません。Launcherで反映状態を確認してください。";
    internal const string Refused = "項目の起動要求が拒否されました。Launcherの終了状態と発行元を確認してください。";

    internal static bool TryStart(Item item, Action<Item> start, Action<string>? report)
    {
        try
        {
            start(item);
            return true;
        }
        catch (Exception ex)
        {
            string reason = ex switch
            {
                ArgumentException or NotSupportedException => "起動データが不正か、登録された起動先を解決できません。",
                IOException or UnauthorizedAccessException or Win32Exception { NativeErrorCode: 2 or 3 or 5 or 53 }
                    => "起動先が見つからないか、アクセスできません。",
                Win32Exception { NativeErrorCode: 1223 } or InvalidOperationException { InnerException: Win32Exception { NativeErrorCode: 1223 } }
                    => "起動がキャンセルされました。",
                _ => "起動処理に失敗しました。"
            };
            string name = string.IsNullOrWhiteSpace(item.Name) ? "選択した項目" : $"「{item.Name}」";
            Report(report, $"{name}を起動できません。{reason}");
            return false;
        }
    }

    internal static void Report(Action<string>? report, string message)
    {
        try { report?.Invoke(message); }
        catch (Exception ex) { Trace.TraceError($"Item launch notification failed: {ex.GetType().Name}"); }
    }

    internal static void ShowColdError(string message) => Report(text =>
    {
        const uint errorForeground = 0x10 | 0x10000;
        if (MessageBoxW(0, text, "JumpList Launcher", errorForeground) == 0)
            Trace.TraceError("Item launch message box could not be displayed.");
    }, message);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint type);
}
