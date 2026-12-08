using Avalonia.Controls;
using Avalonia.Threading;

namespace Launcher.AvaloniaApp;

internal sealed partial class JumpListSlotDialog
{
    private DirectShellService? measurementShell;
    private bool measurementBlocksSettings;
    private bool measurementBusy;
    private readonly TextBlock measurementText = Line("未測定");
    private readonly TextBlock measurementDetails = Line();
    private readonly TextBlock measurementFeedback = Line();
    private readonly TextBlock measurementInstructions = Line();
    private readonly Button beginMeasurement = new() { Content = "測定を開始" };
    private readonly Button armLast = new() { Content = "末尾を選ぶ準備ができた" };
    private readonly Button finishMeasurement = new() { Content = "条件を確認して終了" };
    private readonly Button restoreMeasurement = new() { Content = "中止して構成を復旧" };
    private readonly CheckBox confirmConditions = new()
    {
        Content = "連番が連続し、スクロールせず、同じ表示条件で確認した"
    };
    private SlotMeasurementSession? measurementSession;
    private Guid? confirmedSession;

    internal string? MeasurementCompletionNotice { get; private set; }

    private Control MeasurementControls(DirectShellService service)
    {
        measurementShell = service;
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(measurementText);
        panel.Children.Add(measurementInstructions);
        panel.Children.Add(Buttons(beginMeasurement, armLast));
        panel.Children.Add(confirmConditions);
        panel.Children.Add(Buttons(finishMeasurement, restoreMeasurement));
        panel.Children.Add(measurementFeedback);
        beginMeasurement.Click += async (_, _) =>
        {
            MeasurementCompletionNotice = null;
            var conditions = CaptureConditions();
            await RunMeasurement(() => Task.Run(() => settings.WithSettledJournal(values =>
                service.StartMeasurement(conditions with { Registry = values }))));
        };
        armLast.Click += async (_, _) =>
        {
            if (measurementSession is { } session)
                await RunMeasurement(() => Task.Run(() => service.ArmMeasurement(session.Id)));
        };
        finishMeasurement.Click += async (_, _) =>
        {
            if (measurementSession is not { } session || confirmConditions.IsChecked != true) return;
            var conditions = CaptureConditions();
            await FinishMeasurement(service, session, conditions);
        };
        restoreMeasurement.Click += async (_, _) =>
        {
            if (measurementSession is { } session)
                await FinishMeasurement(service, session, null);
        };
        confirmConditions.IsCheckedChanged += (_, _) => RefreshMeasurement();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) => RefreshMeasurement();
        Opened += (_, _) => { RefreshMeasurement(); timer.Start(); };
        Closing += (_, args) => { if (measurementBusy) args.Cancel = true; };
        Closed += (_, _) => timer.Stop();
        return panel;
    }

    private SlotMeasurementConditions CaptureConditions()
    {
        var screen = Screens.ScreenFromWindow(this);
        return new(settings.Read().Values, Environment.OSVersion.VersionString, screen?.Scaling,
            screen?.Bounds.Width, screen?.Bounds.Height);
    }

    private Task FinishMeasurement(DirectShellService service, SlotMeasurementSession session,
        SlotMeasurementConditions? conditions) =>
        RunMeasurement(() => Task.Run(() => service.FinishMeasurement(session.Id, conditions)),
            completion: outcome => MeasurementNotice(service, session, conditions is not null, outcome));

    private static string MeasurementNotice(DirectShellService service, SlotMeasurementSession session,
        bool finishing, DirectShellOutcome outcome)
    {
        if (outcome == DirectShellOutcome.Unknown) return "復旧の完了を確認できません。測定状態を確認してください。";
        if (outcome == DirectShellOutcome.Busy) return "別の操作が進行中です。測定状態を確認してください。";
        if (outcome is not (DirectShellOutcome.Normal or DirectShellOutcome.Alternative))
            return "構成を復旧できませんでした。測定状態を確認してください。";

        try
        {
            var (remaining, result, recovery) = service.ReadMeasurement();
            if (remaining is null && !string.IsNullOrEmpty(recovery))
            {
                if (!finishing) return "測定を中止し、" + recovery;
                if (result is { Confirmed: true } && result.Started == session.Started)
                    return "測定が完了しました。" + recovery;
                return recovery;
            }
        }
        catch (Exception ex) when (JumpListSlotJournalStore.IsStorageFailure(ex)) { }
        return "復旧の完了を確認できません。測定状態を確認してください。";
    }

    private async Task RunMeasurement(Func<Task<DirectShellOutcome>> run,
        Func<DirectShellOutcome, string>? completion = null)
    {
        if (measurementBusy) return;
        measurementBusy = true;
        measurementFeedback.Text = "";
        try
        {
            RefreshMeasurement();
            var result = await run();
            if (completion is not null)
                MeasurementCompletionNotice = completion(result);
            measurementFeedback.Text = (completion is not null ? MeasurementCompletionNotice : null) ?? (result switch
            {
                DirectShellOutcome.Normal or DirectShellOutcome.Alternative or DirectShellOutcome.Skipped => "",
                DirectShellOutcome.Unchanged => "測定を開始できませんでした。",
                DirectShellOutcome.Rejected => "操作できません。確定済みの構成と現在の測定状態を確認してください。",
                DirectShellOutcome.Busy when measurementSession is not null => "測定中です。測定を終了するか、構成を復旧してください。",
                DirectShellOutcome.Busy => "別の操作が進行中です。完了後に再試行してください。",
                _ => "処理の完了を確認できません。復旧が必要です。"
            });
        }
        finally
        {
            measurementBusy = false;
            RefreshMeasurement();
        }
    }

    private void RefreshMeasurement()
    {
        if (measurementShell is not { } service) return;
        var previousBlocked = measurementBlocksSettings;
        try
        {
            var (session, result, recovery) = service.ReadMeasurement();
            measurementSession = session;
            if (confirmedSession != session?.Id)
            {
                confirmedSession = session?.Id;
                confirmConditions.IsChecked = false;
            }
            measurementBlocksSettings = session is not null || measurementBusy;
            bool owned = session is not null && service.OwnsMeasurement(session);
            bool ready = owned && session!.Ready;
            beginMeasurement.IsEnabled = !measurementBlocksSettings && service.ReadReplaySnapshot() is not null;
            beginMeasurement.IsVisible = session is null;
            armLast.IsVisible = ready && session is { First: not null, LastArmed: false };
            armLast.IsEnabled = !measurementBusy;
            restoreMeasurement.IsVisible = session is not null;
            restoreMeasurement.IsEnabled = !measurementBusy;
            confirmConditions.IsVisible = finishMeasurement.IsVisible = ready && session?.Last is not null;
            finishMeasurement.IsEnabled = !measurementBusy && confirmConditions.IsChecked == true;
            var conditions = result is null ? null : CaptureConditions();
            measurementText.Text = result is null ? "未測定" :
                $"前回の実測 {result.Count}件{(result.LowerBound ? "以上" : "")}" +
                (result.Conditions == conditions ? "" : "（現在と測定条件が異なります）");
            measurementInstructions.Text = session switch
            {
                null => recovery ?? (beginMeasurement.IsEnabled ? "" : "測定には反映済みの構成が必要です。"),
                _ when !ready => "測定が中断されています。復旧操作を行ってください。",
                { First: null } => "既存のピンからJumpListを開き、最初に表示された測定項目を選んでください。測定中はピン留めや項目の削除を避けてください。",
                { LastArmed: false } => $"先頭は {session.First} 番です。末尾を選ぶ準備ができたらボタンを押してください。",
                { Last: null } => "JumpListを開き直し、スクロールせず最後に表示された測定項目を選んでください。",
                _ => $"先頭 {session.First} 番、末尾 {session.Last} 番。条件を確認できない場合は中止して復旧してください。"
            };
            measurementDetails.Text = result is null
                ? (session?.BeginListSlots is uint slots ? $"測定中の BeginListSlots: {slots}" : "BeginListSlots: 未取得") :
                $"{result.Started.ToLocalTime():g} / BeginListSlots: {result.BeginListSlots?.ToString() ?? "未取得"} / 要求 {result.Requested}件 / {result.First}～{result.Last} 番\n" +
                $"測定時 HKCU: {DescribeTechnical(result.Conditions.Registry.User)} / HKLM: {DescribeTechnical(result.Conditions.Registry.System)} / 優先候補: {DescribeTechnical(result.Conditions.Registry.Preferred)}\n" +
                $"{result.Conditions.OS} / DPI倍率 {result.Conditions.Scale} / {result.Conditions.Width}×{result.Conditions.Height}\n" +
                $"表示条件: ユーザー確認済み / 復旧: {result.RecoveryOutcome} / {result.RecoveryDetail}";
        }
        catch (Exception ex) when (JumpListSlotJournalStore.IsStorageFailure(ex))
        {
            measurementBlocksSettings = true;
            beginMeasurement.IsEnabled = false;
            armLast.IsEnabled = finishMeasurement.IsEnabled = restoreMeasurement.IsEnabled = false;
            measurementInstructions.Text = "測定状態を読み取れません。";
        }
        if (previousBlocked != measurementBlocksSettings && displayed is { } view)
        {
            follow.IsEnabled = specify.IsEnabled = input.IsEnabled = !measurementBlocksSettings && view.CanChange;
            undo.IsEnabled = !measurementBlocksSettings && view.CanUndo;
        }
        UpdateDraft();
    }
}
