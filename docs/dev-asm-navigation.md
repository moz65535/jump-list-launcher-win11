# Dev の MASM ナビゲーション

Dev ビルドのみ、Next/Previous の JumpTask を同じ配置ディレクトリの
`JumpNavAsm.exe` に向ける。Arguments は厳密に `n` / `p` の1文字。
RunItem、サンプル起動、アイコン、項目順、AUMID、設定・IPC 名は従来どおり。
`JumpCommand.exe` とその CRT は RunItem と旧ナビゲーションリンクのため保持する。
Stable は既存の C++ helper を使い、MASM helper も受信クラスも含めない。

## 受信と寿命

DevNavigationReceiver は WPF Dispatcher スレッドで RegisterClassExW / CreateWindowExW
を使い、HWND_MESSAGE 配下に `JumpListLauncher.Win11.Dev.AsmNavigation.v1` を生成する。
固定クラス名を直接指定できるため、既存 WPF ウィンドウへの Hook よりこの方法を採用した。
WndProc の参照はインスタンスが保持する。非表示時も受信できる。

WM_APP + 0x50、wParam が小文字 n/p、lParam が0の場合だけ Dispatcher へ投入し、
App の既存 ChangeGroup を呼ぶ。グループ保存・UI・JumpList Apply の別実装は作らない。
終了確認が通った後に受信口を破棄し、OnExit も後始末する。投入済み処理は終了時に抑止する。
登録失敗はログへ記録して本体起動を継続する。破棄失敗時は native callback の参照を保持する。

MASM は引用符付き EXE パス、半角スペース1個、n/p だけを受け付ける。
GetCommandLineW / FindWindowExW / PostMessageW / ExitProcess の4 API のみ使用する。
ACK、待機、再送、自動起動、任意実行、CRT、Named Pipe は追加しない。終了値は常に0であり、
ナビゲーション成功の確認には使えない。クラス名は認証ではなく、同一セッション内の偽装や
UIPI による配送失敗、終了との競合、メッセージ欠落を防ぐ保証はない。

## ビルドと隔離検証

既存 Build-Native.ps1 の Dev 分岐から Build-DevNavAsm.ps1 を呼ぶ。
VS 2026 x64 MASM/link と Windows SDK が必要。未導入なら失敗し、インストールしない。
Configuration は既存指定を継承し、チャンネル判定は LauncherChannel を使う。
Dev の native 出力に JumpNavAsm.exe を生成し、Launcher.csproj の Dev 条件付き Content で
出力・publish に含める。既存のビルド出力・チャンネル識別の契約は変更しない。

テスト用には Build-DevNavAsm.ps1 -TestScope <32桁GUID> が別ディレクトリと
`.test-<GUID>` クラスを生成する。製品クラス用 EXE を稼働中 Dev に送信してはならない。
DevNavigationReceiverTests は GUID で隔離した STA Dispatcher、偽の Apply、私有設定、
一時 ShellLink だけを使用する。実 Start Menu、タスクバーピン、JumpList を更新しない。
スペースの有無が異なる EXE パスで、実 ShellLink 起動から n/p の配送まで確認する。

本統合の隔離テスト成功は実機配備・性能改善の完了を意味しない。
配備、通常 Windows の初回/連続/S4復帰/再起動後の計測は別工程とする。
