# M3-C3a: EXEの管理者権限起動

作業日: 2026-10-14（JST）。終端マーカー確認後に着手した。
開始時: master、HEAD `edd799bd028ce804d2fa95d3b86c0157afd35478`、Git Clean。
指示書のTargetType.Exeは既存モデルのTargetType.Executableとして扱う。
列挙値、LauncherItem、スキーマv1、保存形式、IPC v1/v2、C++ヘルパーは変更しない。

## 通常・管理者起動の経路

登録済みitemIdを検索し、アイテム・グループの有効状態を確認する。
絶対.exeパス、ファイル存在、引数のnull/NUL/長さ、絶対実在作業ディレクトリ、
WindowState、ShortcutMode、SourceShortcutPathを従来のEXE検証で確認する。
実行ファイル形式等のOS側の有効性判定も、従来どおりWindowsへ委譲する。

通常EXEはUseShellExecute=false、Verb空文字のままProcess.Startを呼ぶ。
RunAsAdministrator=trueのEXEだけ、検証後にUseShellExecute=true、Verb=runasへ切り替える。
EXE以外の明示的な管理者指定は引き続きLaunchRejected。
Shortcut保存フラグによる管理者起動の拒否も維持する。

FileNameは検証済み絶対EXEパス、Argumentsは元の文字列、WorkingDirectoryは検証済み絶対パス。
WorkingDirectory未指定/空なら従来どおりEXEの親ディレクトリを使用する。
Normal/Minimized/Maximizedは同じProcessWindowStyleを設定する。
cmd.exe/PowerShellのラッパーや、自前のShellコマンド文字列連結は追加しない。
UACの承認・拒否・昇格はWindowsに委譲し、通常権限へのフォールバック・自動再試行は行わない。
Launcher自身や要求送信C++ヘルパーの起動モード・マニフェストは変更しない。
資格情報の保持、独自昇格、UAC回避、自動承認、サービスは追加しない。

## .NET/Windows APIと設定の意味

使用APIは既存System.Diagnostics.Process.Start(ProcessStartInfo)。
この環境のMicrosoft.NETCore.App/Microsoft.WindowsDesktop.Appは10.0.12。
[.NET 10.0.12 Windows実装](https://github.com/dotnet/runtime/blob/v10.0.12/src/libraries/System.Diagnostics.Process/src/System/Diagnostics/Process.Win32.cs)
を確認し、Shell経路でShellExecuteExWへlpFile/lpVerb/lpParameters/lpDirectory/nShowを渡すことを確認した。
MTAから呼んだ場合のSTA生成・Shell要求の完了待ちは.NET側が担当する。
この待機はRunItemDispatchが作成するバックグラウンド処理上で行われる。

[WorkingDirectoryの公開仕様](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.processstartinfo.workingdirectory?view=net-10.0)
はUseShellExecuteの値による意味の違いを説明している。
今回FileNameは常に絶対パスであり、実装上WorkingDirectoryはlpDirectoryへ渡される。
設定値を無視・置換せず、起動境界までの保持をテストした。
実際の昇格後の子プロセスの作業ディレクトリ、引数解釈、表示状態は今回実機検証していない。
Windows/関連ハンドラー/子プロセスが要求をどう反映するかまでは保証しない。
現在の設定モデルは環境変数注入・ストリームリダイレクト・資格情報指定を持たず、今回も追加しない。

## 結果・エラー分類

起動境界が戻る前にacceptedを返さない。子プロセスの処理完了・終了コードは待たない。
返されたProcessはusingでDisposeする。
管理者EXEはShell要求が例外なく戻れば、Processがnullでも既存Shell受理契約と同じくaccepted。
通常EXEのnullは従来どおりfailed/LaunchFailed。

| 条件 | 応答 |
|---|---|
| 昇格Shell要求が成功して戻る | accepted |
| 昇格経路のWin32 1223 | failed / UacCancelled |
| Win32 5 | failed / AccessDenied |
| 起動時のWin32 2/3 | failed / TargetNotFound |
| 起動前にEXE不存在 | rejected / TargetNotFound |
| 不正設定・不正EXE指定 | rejected / LaunchRejected |
| その他の昇格Shell起動エラー（193/740/1155等） | failed / LaunchFailed |
| 通常EXEのWin32 740 | 従来どおりrejected / LaunchRejected |
| 通常EXEのWin32 1223 | 従来どおりfailed / LaunchFailed |
| UnauthorizedAccessException | failed / AccessDenied |
| InvalidOperationException/ArgumentException/IOException | failed / LaunchFailed |

Win32エラー/管理例外はログへ記録する。アクセス拒否をUACキャンセルとは扱わない。
起動前のキャンセルは起動サービスから伝播し、既存IPC DispatcherがTimeout契約へ変換する。

## UI・IPC・終了時の所有権

RunItemDispatchの背景対象に、RunAsAdministrator=trueのExecutableを追加した。
UI Dispatcher上で設定コレクションのスナップショットを取得し、背景側は不変の設定recordを参照する。
通常EXE・Shortcut・URI・InternetShortcut・FolderのUI経路と、KnownFolder/ShellItemの背景経路は維持する。
NEXT/PREV、JumpList更新、画面更新は従来のDispatcher上で実施する。

既存IpcV2Dispatcherの処理中requestId予約・Busy・完了結果キャッシュ・別内容の再使用拒否は変更しない。
応答期限の取消し後も、開始済みProcess.Startを強制中断しない。
遅れて受理/キャンセル/アクセス拒否が返った結果を同じキャッシュへ反映し、二重起動しない。
RunItemDispatch.StopAsyncと既存WindowClosingによって、起動処理終了までプロセス寿命を保持する。
IPCのRunItem payloadは引き続きitemIdのみ。runAsAdministratorを追加する要求は拒否される。

## 検証

ElevatedExeLaunchTests（30件）とElevatedExeDispatchTests（6件）を追加。
Process.Start境界を差し替え、実UAC・資格情報入力・実管理者プロセス起動は行わない。
通常/昇格の設定値、null受理差、Process.Dispose、エラー分類、拒否、フォールバックなし、
設定JSON往復とIPCフラグ注入拒否を確認した。
既存の「EXE管理者指定は未対応」データは引数nullの不正設定へ置換し、拒否Assertを維持した。
通常EXEの1223分類維持のテストも追加した。

同期イベントで偽の昇格起動境界を待機させ、成功/1223/5 × 応答期限内/期限後の6組合せを確認した。
Dispatcher応答、MainWindowのNEXT/PREV、JumpList ApplyのUI所有、受理前未完了、Busy、
実行回数1回、期限後の遅延結果キャッシュ、終了待機、別内容のrequestId再使用拒否を確認した。
固定Sleepによる成功判定は使用しない。
これらはOS起動境界のシミュレーションであり、実セキュアデスクトップ中のUI操作の証明ではない。

| 検証 | Debug | Release |
|---|---|---|
| Launcher.Managed.slnビルド | 成功、警告0・エラー0 | 成功、警告0・エラー0 |
| 関連C#テスト | 458 PASS、失敗0、スキップ0 | 458 PASS、失敗0、スキップ0 |

TRX: artifacts/m3-c3a/related-Debug.trx、related-Release.trx。
関連範囲は両ElevatedExeクラス、ItemLaunchServiceTests、KnownFolderDispatchTests、KnownFolderLaunchTests、
ShellItemLaunchTests、FolderLaunchTests、ShellTargetLaunchTests、ShortcutLaunchTests、
IpcV2ProtocolTests、SettingsTests、NativeRunItemValidGuidGetsExplicitRejectedNonNamespaceResponse。
全C#・C++回帰は今回実施しない。
JumpListの実登録更新は行わず、復元不要。通常設定、Explorer、ピン留め、レジストリ、
UAC設定、セキュリティポリシーを変更しない。

## 未検証事項・残存リスク

実UACの承認/拒否、標準ユーザーの資格情報ダイアログ、実昇格プロセスのトークン・表示・cwd・引数は未検証。
セキュアデスクトップ中の通常UI操作は保証しない。
UAC/Shell要求が無期限に停止するとUIは応答してもアプリ終了待機は続く。
異なるrequestIdによる複数の長時間起動は並行し得る。
既存requestIdキャッシュの保持期間後の再要求や、アプリ再起動をまたぐ永続的重複抑制は今回の対象外。
ネイティブ資源の長時間リーク計測は未実施。
EXE以外の昇格、設定編集UI、ドラッグ＆ドロップ、新規IPCには着手しない。

変更ファイル:

- src/Launcher/ItemLaunchService.cs
- src/Launcher/RunItemDispatch.cs
- tests/Launcher.Tests/ItemLaunchServiceTests.cs
- tests/Launcher.Tests/ElevatedExeLaunchTests.cs（追加）
- tests/Launcher.Tests/ElevatedExeDispatchTests.cs（追加）
- docs/m3-c3a.md（追加）

git diff --checkを確認し、scripts/Export-ReviewDiff.ps1でreview.diffを生成する。
review.diffはignoredのまま、内容を読まずサイズのみ報告する。
master、HEAD edd799bd028ce804d2fa95d3b86c0157afd35478を維持し、未ステージ・未コミット。
commit/pushは行わない。

判定: **M3-C3a PASS candidate**。
外部レビュー・全回帰・コミットは次ターン。報告後に停止する。
