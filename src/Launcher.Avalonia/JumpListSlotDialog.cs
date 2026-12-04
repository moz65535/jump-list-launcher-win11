using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Launcher.AvaloniaApp;

internal sealed partial class JumpListSlotDialog : Window
{
    private const string FollowWindows = "Windowsの設定に従う";
    private const string Impact = "設定値が大きいほど表示できる項目数が増える傾向がありますが、設定値と実際の表示件数は一致しない場合があります。この設定は他のアプリのジャンプリストにも影響します。";

    private readonly JumpListSlotSettings settings;
    private readonly TextBlock current = Line();
    private readonly TextBlock status = Line();
    private readonly TextBlock feedback = Line();
    private readonly TextBlock diagnostics = Line();
    private readonly TextBlock operationDetail = Line();
    private readonly RadioButton follow = new() { Content = FollowWindows, GroupName = "SlotMode" };
    private readonly RadioButton specify = new() { Content = "表示件数の上限を調整する", GroupName = "SlotMode" };
    private readonly TextBox input = new() { Width = 132, MaxLength = 10, PlaceholderText = "設定値（1～100）" };
    private readonly Button apply = new() { Content = "適用" };
    private readonly Button undo = new() { Content = "直前の変更を元に戻す" };
    private SlotRegistryView? displayed;

    internal JumpListSlotDialog(JumpListSlotSettings settings, bool review, Action<int>? selectScenario,
        DirectShellService? shell = null, Func<string, Task<DirectShellOutcome>?>? simulate = null,
        Func<Task<DirectShellOutcome>>? prepareFake = null)
    {
        this.settings = settings;
        Title = "JumpList表示件数";
        Width = 565;
        Height = 585;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var rows = new StackPanel { Margin = new Thickness(18, 14), Spacing = 10 };
        if (review)
            rows.Children.Add(Line("UiReview の模擬値と模擬動作です。"));

        var details = new StackPanel { Spacing = 8, Children = { diagnostics, operationDetail } };
        if (shell is not null) details.Children.Add(measurementDetails);
        if (selectScenario is not null)
        {
            selectScenario(0);
            var scenarios = new ComboBox
            {
                ItemsSource = new[] { "HKLM 20", "HKLM 未設定", "HKLM 非対応型", "HKCU 読み取り失敗", "HKLM 範囲外" },
                SelectedIndex = 0
            };
            AutomationProperties.SetName(scenarios, "模擬条件");
            scenarios.SelectionChanged += (_, _) =>
            {
                selectScenario(scenarios.SelectedIndex);
                Reload();
            };
            details.Children.Add(scenarios);
        }

        AutomationProperties.SetName(input, "設定値（1～100）");
        var refresh = new Button { Content = "再読み込み" };
        var close = new Button { Content = "閉じる", IsCancel = true };
        follow.IsCheckedChanged += (_, _) => UpdateDraft();
        specify.IsCheckedChanged += (_, _) => UpdateDraft();
        input.TextChanged += (_, _) => UpdateDraft();
        apply.Click += async (_, _) => await Change(specify.IsChecked == true ? SlotAction.Set : SlotAction.Clear);
        undo.Click += async (_, _) => await Change(SlotAction.Undo);
        refresh.Click += (_, _) => Reload();
        close.Click += (_, _) => Close();

        foreach (var control in new Control[]
        {
            Heading("実測表示件数"), MeasurementControls(shell, simulate, prepareFake),
            Heading("表示件数の設定"), current, follow, specify, Buttons(input),
            Line("「Windowsの設定に従う」を選ぶと、このユーザーの個別設定を解除します。コンピューター全体に設定があれば、引き続き適用されることがあります。"),
            Line(Impact), status, feedback, Buttons(apply), Buttons(undo),
            new Expander { Header = "詳細情報", IsExpanded = false, Content = details, HorizontalAlignment = HorizontalAlignment.Stretch },
            Buttons(refresh, close)
        })
            rows.Children.Add(control);
        Content = new ScrollViewer { Content = rows };
        Reload();
    }

    private void Reload(string message = "", string? detail = null)
    {
        var view = settings.Read();
        displayed = view;
        current.Text = $"現在の設定：{DescribeSetting(view.Values.User, view.Values.System)}";
        follow.IsChecked = view.Values.User == SlotValue.Missing;
        specify.IsChecked = view.Values.User.State == SlotValueState.Dword;
        input.Text = view.Values.User.Number?.ToString(CultureInfo.InvariantCulture) ?? "";
        follow.IsEnabled = specify.IsEnabled = input.IsEnabled = !measurementBlocksSettings && view.CanChange;
        undo.IsEnabled = !measurementBlocksSettings && view.CanUndo;
        UpdateDraft();
        status.Text = StatusText(view);
        status.IsVisible = status.Text.Length > 0;
        feedback.Text = message;
        feedback.IsVisible = message.Length > 0;
        operationDetail.Text = detail;
        operationDetail.IsVisible = !string.IsNullOrEmpty(detail);

        var lines = new List<string>
        {
            $"ユーザー設定（HKCU）：{DescribeTechnical(view.Values.User)}",
            $"システム設定（HKLM）：{DescribeTechnical(view.Values.System)}",
            $"優先候補（過去の観測）：{DescribeTechnical(view.Values.Preferred)}"
        };
        if (view.JournalError is { } error)
            lines.Add(error);
        if (view.Uncertain)
        {
            var last = view.Journal!.LastOperation;
            var value = view.Values.User;
            string comparison = value.State == SlotValueState.ReadFailed ? "現在値を照合できません。" :
                value == last.Planned ? "現在値は変更予定値と一致しています。" :
                value == last.Before.User ? "現在値は変更前の値と一致しています。" :
                "現在値は変更前・変更予定のどちらの値とも一致していません。";
            lines.Add($"前回の処理：{last.Status}。変更前：{DescribeTechnical(last.Before.User)}、予定：{DescribeTechnical(last.Planned)}。{comparison}");
            if (last.Error is { } operationError)
                lines.Add(operationError);
        }
        if (view.Journal?.Undo is { } previous)
            lines.Add($"復元候補のユーザー設定：{DescribeTechnical(previous.Before.User)}");
        diagnostics.Text = string.Join(Environment.NewLine, lines);
        RefreshMeasurement();
    }

    private void UpdateDraft()
    {
        input.IsVisible = specify.IsChecked == true;
        apply.IsEnabled = !measurementBlocksSettings && displayed is { CanChange: true } view &&
            (input.IsVisible
                ? !TryInput(out uint number) || view.Values.User != SlotValue.Dword(number)
                : follow.IsChecked == true && view.Values.User != SlotValue.Missing);
    }

    private bool TryInput(out uint number) =>
        uint.TryParse(input.Text, NumberStyles.None, CultureInfo.InvariantCulture, out number) &&
        JumpListSlotSettings.IsInRange(number);

    private static string StatusText(SlotRegistryView view)
    {
        if (view.JournalError is not null)
            return "元に戻すための記録を確認できないため、設定操作を停止しました。";
        if (view.Uncertain)
            return "前回の操作が完了したか確認できないため、設定操作を停止しました。";
        if (!view.Values.CanCompare)
            return "設定を読み取れないため操作できません。再読み込みしてください。";
        if (!view.Values.User.CanRestore)
            return "個別設定がこの画面で扱えない形式のため、現在の設定を保持します。";
        if (view.Journal?.Undo is not null && !view.CanUndo)
            return "現在の個別設定が前回の操作直後と異なるため、元に戻せません。";
        return "";
    }

    private async Task Change(SlotAction action)
    {
        uint? requested = null;
        if (action == SlotAction.Set)
        {
            if (!TryInput(out uint number))
            {
                feedback.Text = "設定値は1～100の整数で入力してください。";
                feedback.IsVisible = true;
                input.Focus();
                return;
            }
            requested = number;
        }

        var confirmation = settings.Prepare(action, requested);
        if (confirmation is null || displayed is not { } view ||
            confirmation.Before != view.Values || confirmation.Journal != view.Journal)
        {
            Reload("設定を再読み込みしました。現在の設定を確認してから操作し直してください。");
            return;
        }

        bool approved = await Confirm(confirmation);
        var result = settings.Execute(confirmation, approved);
        if (result.Outcome == JumpListSlotSettings.Outcome.Cancelled)
        {
            feedback.Text = "取り消しました。";
            feedback.IsVisible = true;
            return;
        }

        string message = result.Outcome switch
        {
            JumpListSlotSettings.Outcome.Confirmed => action switch
            {
                SlotAction.Clear => "個別設定を解除しました。",
                SlotAction.Undo => "直前の変更を元に戻しました。",
                _ => "このユーザーの設定値を変更しました。"
            },
            JumpListSlotSettings.Outcome.Changed => "確認後に設定または復元記録が変わったため中止しました。現在の設定を確認してください。",
            JumpListSlotSettings.Outcome.Busy => "別のLauncherが設定を変更中です。完了後に再確認してください。",
            JumpListSlotSettings.Outcome.SaveFailed => "元に戻すための記録を利用できないため中止しました。",
            _ => "設定操作が完了したか確認できません。"
        };
        Reload(message, result.Detail);
    }

    private Task<bool> Confirm(JumpListSlotSettings.Confirmation change)
    {
        var (title, explanation, approve) = change.Action switch
        {
            SlotAction.Clear => ("個別設定の解除", "このユーザーの個別設定を解除し、Windowsの設定に従います。", "個別設定を解除する"),
            SlotAction.Undo => ("直前の変更を元に戻す", "直前の操作を行う前の個別設定に戻します。", "元に戻す"),
            _ => ("設定値の変更", "このユーザーの設定値を変更します。", "変更する")
        };
        var cancel = new Button { Content = "取消", IsCancel = true };
        var accept = new Button { Content = approve };
        var dialog = new Window
        {
            Title = title, Width = 495, Height = 320,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer
            {
                Content = new StackPanel
                {
                    Margin = new Thickness(18), Spacing = 10,
                    Children =
                    {
                        Heading(title), Line(explanation),
                        Line($"現在の設定：{DescribeSetting(change.Before.User, change.Before.System)}"),
                        Line($"変更後の設定：{DescribeSetting(change.Planned, change.Before.System)}"),
                        Line(Impact), Buttons(cancel, accept)
                    }
                }
            }
        };
        cancel.Click += (_, _) => dialog.Close(false);
        accept.Click += (_, _) => dialog.Close(true);
        dialog.Opened += (_, _) => cancel.Focus();
        SettingsDialog.FitToScreen(dialog, this);
        return dialog.ShowDialog<bool>(this);
    }

    private static string DescribeSetting(SlotValue user, SlotValue system) => user.State switch
    {
        SlotValueState.Missing => $"{FollowWindows}（{DescribeSystem(system)}）",
        SlotValueState.Dword when user.Number is uint number && JumpListSlotSettings.IsInRange(number) => $"設定値 {number}",
        SlotValueState.Dword => $"設定値 {user.Number}（この画面で入力できる範囲外）",
        SlotValueState.Unsupported => "この画面で扱えない個別設定",
        _ => "個別設定を読み取れません"
    };

    private static string DescribeSystem(SlotValue system) => system.State switch
    {
        SlotValueState.Missing => "コンピューター全体の設定値なし",
        SlotValueState.Dword when system.Number is uint number && JumpListSlotSettings.IsInRange(number) => $"コンピューター全体の設定値は {number}",
        SlotValueState.Dword => $"コンピューター全体の設定値は {system.Number}。この画面で入力できる範囲外",
        SlotValueState.Unsupported => "コンピューター全体にこの画面で扱えない設定あり",
        _ => "コンピューター全体の設定を読み取れません"
    };

    private static string DescribeTechnical(SlotValue value) => value.State switch
    {
        SlotValueState.Missing => "未設定",
        SlotValueState.Dword when value.Number is uint number && JumpListSlotSettings.IsInRange(number) => $"{number}（REG_DWORD）",
        SlotValueState.Dword => $"{value.Number}（REG_DWORD、入力範囲外）",
        SlotValueState.Unsupported => $"非対応型または形式（型番号 {value.Type}）",
        _ => "読み取り失敗" + (value.Detail is null ? "" : $"（{value.Detail}）")
    };

    private static TextBlock Line(string text = "") => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static TextBlock Heading(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 18, FontWeight = FontWeight.SemiBold
    };

    private static WrapPanel Buttons(params Control[] children)
    {
        var panel = new WrapPanel { ItemSpacing = 8, LineSpacing = 8, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }
}
