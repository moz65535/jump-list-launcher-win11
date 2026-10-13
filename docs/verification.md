# M1検証・変更記録

この前半はM1時点の履歴です。最新のM2記録は末尾にあります。

検証日: 2026-10-12。対象はこのプロジェクトのみ。commit / pushは実行していません。

## 1. Phase Aの既存テスト

既存ソースを変更する前にREADMEのTest.ps1をDebug/Releaseで実行しました。

| 構成 | C++引数テスト | C#テスト | うちネイティブ連携 | ビルド |
| --- | --- | --- | --- | --- |
| Debug/x64 | 7成功、0失敗 | 4成功、0失敗 | 3成功 | 成功、警告0、エラー0 |
| Release/x64 | 7成功、0失敗 | 4成功、0失敗 | 3成功 | 成功、警告0、エラー0 |

WPF画面のCheckButtonをUI Automationで操作し、JumpCommand 0.1.0の表示と正常終了を確認しました。最初の確認方法はWaitForInputIdle直後のMainWindowHandle=0を準備完了と誤判定しましたが、ウィンドウ生成を待つ方法で成功しました。既存ソースの修正は行っていません。

既存テストの範囲は、7種類の引数解析、実際のEXEからのバージョン取得、存在しないEXE、ヘルプ出力と正常終了、不明引数の標準エラーと終了コードです。IPCやWindowsサブシステムは既存テストの対象外でした。

Phase Aのネイティブ出力はartifacts/native/<Configuration>でした。M1ではartifacts/native/x64/<Configuration>へ分離しています。

## 2. 実装した機能

WindowsサブシステムのC++ヘルパー、--next/--prev、固定8バイトの名前付きパイプIPC、明示ACL、期限付きWin32 I/O、Dispatcherによる2グループ変更、ファイルログ、WPF終了時の停止と回収、ビルド成果物の構成・アーキテクチャ分離を実装しました。JumpList自体は未実装です。

## 3. 変更・追加ファイル

変更（19ファイル）:

- .gitignore
- Directory.Build.props
- Directory.Build.targets
- README.md
- scripts/Build.ps1
- scripts/Test.ps1
- scripts/Export-ReviewDiff.ps1
- src/JumpCommand/CommandLine.h
- src/JumpCommand/main.cpp
- src/JumpCommand/JumpCommand.vcxproj
- src/Launcher/App.xaml
- src/Launcher/App.xaml.cs
- src/Launcher/AssemblyInfo.cs
- src/Launcher/MainWindow.xaml
- src/Launcher/MainWindow.xaml.cs
- tests/JumpCommand.Tests/main.cpp
- tests/JumpCommand.Tests/JumpCommand.Tests.vcxproj
- docs/architecture.md
- docs/verification.md

追加（10ファイル）:

- scripts/Build-Native.ps1
- src/JumpCommand/IpcClient.h
- src/JumpCommand/IpcClient.cpp
- src/Launcher/CommandPipeServer.cs
- src/Launcher/IpcProtocol.cs
- src/Launcher/IpcLog.cs
- tests/Launcher.Tests/IpcIntegrationTests.cs
- tests/Launcher.Tests/WpfLifecycleTests.cs
- docs/ipc-protocol.md
- docs/manual-verification.md

GitにHEADがないため、Git上では初期構成を含む全37ファイルが未追跡です。この一覧はM1で変更したものを初期構成と比較して整理しています。既存のC#4テストはコードと期待値を変更していません。C++の既存7ケースも保持しています。

## 4. ビルド結果

Build.ps1によるDebug/Releaseはともに成功、警告0、エラー0。Visual StudioのMSBuildによるJumpListLauncher.slnのDebug/x64・Release/x64も成功しました。通常のdotnet build Launcher.Managed.slnでもネイティブビルド連携を確認しています。

PlatformTarget=x86はビルドエラーで拒否しました。DebugのネイティブEXEだけを一時退避し、コピー元がない場合にビルドが失敗することを確認後、元の場所へ戻しました。古いコピーが存在していても成功扱いしません。

## 5. テスト結果

| 構成 | C++ | C# | 失敗 | スキップ |
| --- | --- | --- | --- | --- |
| Debug/x64 | 11成功 | 33成功 | 0 | 0 |
| Release/x64 | 11成功 | 33成功 | 0 | 0 |

C#の内訳は既存4件と新規29件です。連続24回のヘルパー起動、途中切断からの20回の復旧、異常・過大応答、入力サイズ制限、期限切れ、ハンドラー障害、ACL、二重受信サーバー拒否、EXE配置、実WPFのライフサイクルを検証しました。

実WPFテストでは、NEXTで1、PREVIOUSで0、最小化中のNEXTで1になり、最小化状態が保たれることを確認しました。クライアントが未送信のまま接続中にWPFを閉じても、停止ログと終了コード0になり、終了後のヘルパーは3になります。

全体ソリューションのビルド後にも、Debug/Releaseの配置一致・PE確認テストを各1件再実行して成功しています。意図的なx86・欠落成果物の負のビルド検証は、上表のテスト失敗数には含めません。

| 要件 | 確認 |
| --- | --- |
| A/B Debug・Releaseビルド | 成功 |
| C/D/E 既存C++・C#・連携テスト | 成功 |
| F/G/H NEXT・PREVIOUS・グループ変更 | 成功 |
| I 最小化中の通信 | 実WPFで成功 |
| J WPF不在・終了後の接続失敗 | 成功 |
| K 不正引数 | 成功 |
| L 不正コマンド・過大入力 | 拒否、処理なし、次の正常要求へ復旧 |
| M タイムアウト | 接続ビジー、ネイティブ受信、WPF読み取り・ハンドラーで成功 |
| N 黒窓なし | PEのWindowsサブシステムとCreateNoWindow=false起動を自動確認。目視は未検証 |
| O 連続実行 | 24回成功、途中切断からの20回復旧 |
| P WPF終了時の停止 | 実WPFと接続・読み取り・ハンドラー待機の停止試験で成功 |

## 6. IPC方式・プロトコル

メッセージモードのWindows Named Pipeを使用します。JLC1NEXT/JLC1PREVを送り、JLC1OKAY/NOPE/FAILを受け取ります。同じログオンSIDにのみ許可し、NETWORKを拒否します。詳細はipc-protocol.mdを参照してください。

## 7. 黒窓対策

リンクのSubSystemをWindowsへ変更し、wWinMainを使用しています。AllocConsole、AttachConsole、MessageBoxはありません。テストではCreateNoWindow=falseで実際のヘルパーを起動し、PEがAMD64かつWindows GUIサブシステムであることを検証しています。

## 8. 未検証事項

Explorerやコマンドライン単独起動で黒窓が一瞬も出ないことの目視、別ユーザー/ネットワークからの拒否の実機操作、ネイティブ送信待機の強制タイムアウト、キャンセルを完了しない障害ドライバーは未検証です。manual-verification.mdに手順と範囲を記載しています。

## 9. 既知の問題・制約

重大な未解決の実装欠陥は確認していません。応答喪失時はグループ変更済みの可能性があり、自動再送・重複排除は行いません。テストは同じログオン内のLauncherを閉じて直列実行する必要があります。ログのローテーションはPoCの範囲外です。

開発中にログオンSID取得と未読応答の切断処理の問題を修正しました。TokenLogonSidの直接取得、応答後の期限付き切断待ち、サイズ超過の即時拒否で対処し、全テストを再実行しています。

## 10. review.diff

READMEのExport-ReviewDiff.ps1で初期構成を含む差分を生成します。未追跡ファイルも含み、バイナリ成果物と他のプロジェクトは含めません。一時インデックス内でgit apply --check --cachedを行い、通常のGitインデックスには適用しません。生成結果のサイズは作業終了時の報告に記載します。

## 11. M2の判断

通信基盤と自動検証は完了しており、M2の実装準備は整っています。黒窓の実機目視確認は残っています。M2は別の開始指示に従い、今回の作業では着手していません。

環境: Windows 11 x64、.NET SDK 10.0.401 / Runtime 10.0.12、Visual Studio 2026 18.10.12224.181、MSVC v145。

# M2検証・変更記録

検証日: 2026-10-12。M1の履歴は上記に保持しています。

## 1. 事前ビルド・テスト

コード変更前に正式なTest.ps1をDebug/Releaseで実行し、各構成でC++11件・C#33件、計44件成功。失敗0・スキップ0・警告0・エラー0でした。黒窓はWindowsサブシステムの検証を維持し、目視は未完了です。

## 2. JumpList機能

System.Windows.Shell.JumpList/JumpTaskで、グループ0（メモ帳・エクスプローラー）とグループ1（Windows PowerShell・コマンドプロンプト）、前/次タスクを登録します。Recent/Frequentはfalse、CustomCategoryは使わずTasks欄です。

## 3. AppUserModelID

AppIdentity.Idをプロセスへ、ウィンドウ表示とJumpList操作前に設定します。HRESULTをログへ記録します。固定IDはJumpListLauncher.Win11で、将来も不用意に変更しません。ショートカット生成はこの定義を読み、IDとEXEを読み戻し検証しています。ピン留めはしていません。

## 4. JumpTask生成

SpecialFolder.System/WindowsからEXEを解決し、存在・絶対パスを確認します。通常アプリは直接EXEをApplicationPathに設定し、切り替えだけがJumpCommand.exeの--next/--prevを使います。タイトル・説明・作業ディレクトリ・アイコンを設定します。アイコン起因のInvalidItemに備え、アイコンなしでの一度の再試行を用意しました。

## 5. グループ変更

既存GroupControllerを維持し、次番号の計算と確定を分離しました。JumpListServiceがApply・拒否項目確認とキャンセル確認後に確定します。再入を拒否し、単一IPCループとDispatcherで接続成立順に処理します。

## 6. IPC接続

8バイト形式と既存期限は変更していません。OKAYはApply・拒否確認・状態確定までの成功で、実画面表示や保存成功の保証ではありません。Apply失敗はFAILとなり、ヘルパーは6で終了します。自動再送はありません。

## 7. 永続化

%LOCALAPPDATA%/JumpListLauncher/state.jsonにgroupを保存します。不正値・破損・読み取り不能は0、保存失敗はログへ記録し動作中の状態を維持します。一時ファイルから同一ディレクトリ内で置換します。ログもLOCALAPPDATAへ移しました。M1のログは削除していません。実WPF試験は環境変数でartifacts以下に保存先を分離します。

## 8. 更新失敗

例外・拒否を成功扱いせず、旧番号のまま旧タスクを再Applyします。復元も失敗した場合はShell state UNKNOWNを記録します。Applyの完全な原子性は保証しません。保存だけの失敗は適用済みグループを戻しません。

## 9. 変更・追加ファイル一覧

変更17ファイル:
- .gitignore、README.md
- src/Launcher/App.xaml.cs、MainWindow.xaml、MainWindow.xaml.cs、IpcProtocol.cs、IpcLog.cs、CommandPipeServer.cs
- src/JumpCommand/main.cpp、IpcClient.cpp、IpcClient.h
- tests/Launcher.Tests/IpcIntegrationTests.cs、WpfLifecycleTests.cs
- docs/architecture.md、ipc-protocol.md、manual-verification.md、verification.md

追加10ファイル:
- src/Launcher/AppIdentity.cs、AppDataPaths.cs、GroupStateStore.cs、SampleJumpTasks.cs、ShellJumpList.cs、JumpListService.cs
- tests/Launcher.Tests/JumpListLogicTests.cs、JumpListShellTests.cs
- scripts/Create-LauncherShortcut.ps1、LauncherShortcut.cs

既存M1テストの削除・スキップ・期待値緩和は行っていません。既存テストの変更は保存先/ログ移動に合わせた実プロセスの隔離・ログパスと、ヘルパーログ出力先の隔離だけです。M1の全アサーションは保持しました。

## 10. ビルド

Test.ps1/Build.ps1のDebug/x64・Release/x64は成功、警告0・エラー0。Visual Studio MSBuildでのJumpListLauncher.sln両構成も成功しました。ソリューション構造・成果物コピー方式は維持し、最新のx64ヘルパーを構成別に配置しています。

## 11. 自動テスト

| 構成 | C++ | C# | 合計成功 | 失敗 | スキップ |
| --- | --- | --- | --- | --- | --- |
| Debug/x64 | 11 | 62 | 73 | 0 | 0 |
| Release/x64 | 11 | 62 | 73 | 0 | 0 |

M1の44件にM2の29件を追加しました。純粋なロジック試験では、タスク生成・直接起動パス・循環・状態確定・保存/復元・不正値・失敗時保持/復元/UNKNOWN・キャンセル・再入を検証しています。失敗注入によるApply/IPC試験はモックであり、Shell表示成功の証明ではありません。

実Shell試験は本物のWPFプロセスで登録、14回の変更、正常終了、再起動、状態復元を検証します。M1の最小化試験も実際のShell更新を伴う形で成功しています。開発中にInvalidDataExceptionのフォールバック不足を修正し、テストは変更せず再実行しました。

## 12. 実環境で確認できた内容

- AppUserModelID設定HRESULT=0。
- 起動時とグループ変更時のShell登録でaccepted=4/rejected=0。
- NEXT/PREVIOUS、連続変更、正常終了、保存されたグループ1の再起動後復元。
- 実WPF最小化中のIPC/Shell更新。
- Debug/Releaseショートカットの生成とEXE/IDの読み戻し一致。

これらは実APIへの登録・ライフサイクル試験です。タスクバーのメニュー表示や選択操作は観測していません。

## 13. ユーザーの目視確認

manual-verification.mdのM2手順（18項目）を用意しました。実メニュー表示、メモ帳/PowerShellの選択による直接起動、再度右クリックした更新結果、タイトル/アイコン/表示順、左クリック復元、ピン整合、瞬間的な黒窓、Explorer再起動後を確認してください。

## 14. パフォーマンス

実Shell試験のログから集計しました。Applyは16回（起動2回＋変更14回）、その他は14回です。

| 構成 | 計測 | 最小ms | 平均ms | 最大ms |
| --- | --- | --- | --- | --- |
| Debug | wWinMain→送信開始 | 0.671 | 0.756 | 0.944 |
| Debug | Dispatcher待機 | 0.065 | 10.739 | 81.090 |
| Debug | Apply | 14.049 | 20.601 | 62.708 |
| Debug | 受信→応答書き込み完了 | 16.190 | 30.720 | 118.928 |
| Release | wWinMain→送信開始 | 0.622 | 0.668 | 0.823 |
| Release | Dispatcher待機 | 0.056 | 12.874 | 92.650 |
| Release | Apply | 13.917 | 20.764 | 64.450 |
| Release | 受信→応答書き込み完了 | 16.249 | 32.900 | 131.447 |

C++はQueryPerformanceCounter、WPFはStopwatchです。wWinMain基準はWindowsローダー/プロセス作成時間を含みません。プロセス間の日時の引き算はせず、それぞれ独立した区間です。受信時ログとDispatcherハンドラー開始にはわずかな呼び出し/ログ時間があります。初回のUI処理待ちが大きくても最大応答は約131msなので1000ms/1500ms期限は延長していません。Apply終了と実画面反映完了は同一視していません。

集計元:
- artifacts/m2-shell/Debug/88aba46bf81244c0932ee3eb94bdefad
- artifacts/m2-shell/Release/80edef583d5f40e3b7ccdd5aec074b43

## 15. 既知の問題・未検証

重大な既知の実装欠陥は確認していません。実画面・ピン留め状態・アプリの実メニュー選択起動・黒窓・Explorer再起動後は未検証です。M1の追加セキュリティ実機試験と送信待機/障害ドライバー強制誘発も残っています。応答喪失では処理済みの可能性があり、自動再送・重複排除はありません。ログのローテーションはPoC対象外です。

## 16. review.diff

既存Export-ReviewDiff.ps1で再生成し、一時インデックスでgit apply --check --cachedを行います。未追跡を含め、成果物・中間ファイル・生成ショートカットと他プロジェクトを除外します。通常のGitインデックスを変更せず、初回HEADなしの方式を維持します。サイズは最終報告に記載します。

## 17. M2完了判定

M2実装完了・実機検証待ち。ビルド、自動試験、Shell登録・更新、IPC、保存復元は成功しています。実メニュー表示・直接起動・更新反映を含む目視条件が未完了なので、M2の全完了とは扱いません。M3には着手せず、commit/pushも行っていません。他のプロジェクトと既存ピンは変更していません。
