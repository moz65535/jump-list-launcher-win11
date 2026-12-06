namespace Launcher.AvaloniaApp;

internal enum ShellRefusal
{
    OperationNotPermitted,
    AppIdentityMismatch,
    InvalidConfiguration,
    ExistingOperationPending,
    StateUnknown,
    DeleteNotConfirmed,
    SuccessfulUpdateRequired,
    GeneralShellDisabled
}

internal sealed class ShellRefusedException(ShellRefusal reason) : InvalidOperationException(reason switch
{
    ShellRefusal.AppIdentityMismatch => "AUMID または実行ファイルが操作対象と一致しません。",
    ShellRefusal.GeneralShellDisabled => "General Distribution の実 Shell 操作は無効です。",
    ShellRefusal.InvalidConfiguration => "操作に必要な設定を確認できません。",
    ShellRefusal.ExistingOperationPending => "別の Shell 操作が実行中か、未完了の journal が残っています。",
    ShellRefusal.StateUnknown => "Shell の状態を確認できません。",
    ShellRefusal.DeleteNotConfirmed => "削除には明示確認が必要です。",
    ShellRefusal.SuccessfulUpdateRequired => "現在のユーザーと AUMID での発行成功と正常終了を確認できません。",
    _ => "現在の起動モードでは Shell 操作を利用できません。"
})
{
    internal ShellRefusal Reason { get; } = reason;
}

