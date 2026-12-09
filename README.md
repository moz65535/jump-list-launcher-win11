# JumpList Launcher for Windows 11

JumpList Launcher は、Windows 11 のタスクバーにあるアプリの右クリックメニュー（JumpList）から、登録したアプリやショートカットを起動するランチャーです。現行版は **Avalonia** です。

- 複数の JumpList を作成し、それぞれに起動項目とカテゴリを設定できます。
- 選んだ JumpList をタスクバーに反映し、「前のJumpList」「次のJumpList」で切り替えられます。
- ランチャーが終了している状態でも、JumpList から登録項目の起動や「前／次」の操作ができます。

## 重要：Windowsのプライバシー設定について

Windows 11 の「設定」→「個人用設定」→「スタート」には、スタートやジャンプリストなどに最近開いた項目を表示する設定があります。項目名は Windows のバージョンによって異なります。

オフの場合、手動で登録した起動項目でも、Windows がカスタムカテゴリの登録を拒否することがあります。カテゴリ追加でアクセス拒否が返ると、JumpList Launcher は固定の項目グループ「Tasks」への代替表示を試みます。この場合は通常のカテゴリ構成が維持されず、Tasks にも Windows の表示件数の制約があります。

カテゴリを使いたい場合は、ご自身の判断で設定をオンにし、アプリで「明示反映」してください。オンにすると、ほかのアプリのジャンプリストや Windows の機能にも最近開いた項目が表示される場合があります。プライバシーを優先する場合は、表示の制限を踏まえてオフのまま使えます。[設定場所と再反映の手順](docs/USER-GUIDE.md#windows-のプライバシー設定)を参照してください。

## 重要：JumpListの表示件数について

アプリに保存した件数、Windows に登録された件数、タスクバーで実際に見える件数はそれぞれ異なります。反映に成功しても、実際の表示は Windows の制約を受けるため、一部の項目が見えない場合があります。

「ツール」→「登録可能件数の測定」から実際の表示件数を確認し、Windows の表示件数設定を調整できます。**1～100 は設定欄で指定できる範囲です。100 を指定しても 100 件の表示は保証されず、アプリで登録できる項目数はこの範囲で制限されません。** 変更は同じ Windows ユーザーが使うほかのアプリの JumpList にも影響する場合があります。[件数設定と解除](docs/USER-GUIDE.md#windows-の表示件数設定)および[測定と復旧](docs/USER-GUIDE.md#表示件数の測定と復旧)を参照してください。

## ダウンロードと動作環境

**Windows 11 x64** と **.NET 10 Runtime x64**（`Microsoft.NETCore.App` 10.x）が必要です。

通常は [最新版のリリース](https://github.com/moz65535/jump-list-launcher-win11/releases/latest) の添付ファイル（Assets）から Inno Setup のインストーラー（*-setup.exe）を入手してください。正式配布はインストーラー版のみです。

- 最新版 1.0.1：[リリースノート](https://github.com/moz65535/jump-list-launcher-win11/releases/tag/v1.0.1) ／ [Setup を直接ダウンロード（Windows x64）](https://github.com/moz65535/jump-list-launcher-win11/releases/download/v1.0.1/JumpListLauncher-win-x64-1.0.1-setup.exe) ／ [SHA-256（SHA256SUMS.txt）](https://github.com/moz65535/jump-list-launcher-win11/releases/download/v1.0.1/SHA256SUMS.txt)
- 初回正式版 1.0.0：[リリースノート](https://github.com/moz65535/jump-list-launcher-win11/releases/tag/v1.0.0) ／ [Setup を直接ダウンロード（Windows x64）](https://github.com/moz65535/jump-list-launcher-win11/releases/download/v1.0.0/JumpListLauncher.Avalonia-win-x64-1.0.0-setup.exe)

1.0.0 から更新する場合は、1.0.1 のインストーラーを上書き実行します。既存の設定・JumpList・タスクバーのピンは維持されます。更新前からのピンには旧製品名が表示される場合がありますが、再ピン留めは必須ではありません。詳細は[ユーザーガイドの既知の制限事項](docs/USER-GUIDE.md#既知の制限事項)を参照してください。

インストーラーとアプリはコード署名されていません。Windows が発行元不明などの警告を表示する場合があります。公式リリースに掲載されている SHA-256 と、入手したインストーラーの SHA-256 を照合できます。チェックサムはコード署名の代替ではありません。

1. [.NET 10 の公式ダウンロード](https://dotnet.microsoft.com/ja-jp/download/dotnet/10.0)から Windows 用 .NET Runtime の x64 版を導入し、インストーラーを実行します。
2. スタートメニューの「JumpList Launcher」から起動し、そのショートカットをタスクバーにピン留めします。
3. 起動項目を追加して「保存」で設定を記録し、「明示反映」で Windows に登録します。タスクバーのピンを右クリックして表示を確認します。

詳しい操作・更新・バックアップは [ユーザーガイド](docs/USER-GUIDE.md) を参照してください。表示件数やカテゴリの表示は Windows が決定します。不具合は [GitHub Issues](https://github.com/moz65535/jump-list-launcher-win11/issues) で報告してください。

## 画面

### メイン画面

![JumpList のカテゴリと起動項目を編集し、右側でプレビューするメイン画面](docs/images/main.png)

### タスクバーの JumpList

![登録項目と前後のリストへ切り替えるタスクを表示したタスクバーの右クリックメニュー（1.0.0 から更新した環境のため、ピンの項目名に旧名称が残っています）](docs/images/taskbar-jumplist.png)

## 開発

.NET 10 SDK と PowerShell 7 を使用します。[開発ルール](AGENTS.md)、[設計判断](docs/DESIGN-DECISIONS.md)、[Avalonia のビルド案内](src/Launcher.Avalonia/README.md)を参照してください。Avalonia は Debug／Release でビルドし、実 GUI・実 Shell は VM 内の製品で検証します。旧 VM ゲートと独自 Setup による検証は、Avalonia の案内に開発履歴として残しています。

## ライセンス

製品本体は [MIT License](LICENSE)（Copyright (c) 2026 moz）です。第三者コード・資産にはそれぞれのライセンスが適用されます。

正式インストーラーでは、実行ファイルと同じフォルダーに [LICENSE](LICENSE)、[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)、各ライセンスの原文を収めた [licenses](licenses/) フォルダーを配置します。

**This product includes DNG technology under license by Adobe Systems Incorporated.**

## 開発履歴

<details>
<summary>旧 WPF PoC の構成と検証手順</summary>

比較用に残している旧 WPF PoC の技術資料です。現行の開発・配布手順は上記の Avalonia の案内を参照してください。

Windows 11 x64 / .NET 10 WPF / C++20 Win32 のPoCです。M3-Aは2026-10-13に正式PASS。
M3-BではIPC v2、単一インスタンス、ヘルパーからの未起動時復旧を追加しました。M3-Bの外部レビュー・手動確認は未完了です。

### M3-B の構成

通常の`--next`/`--prev`はHello交換付きv2を優先し、停止中なら同じ出力フォルダのLauncher.exeを
`--background`で起動します。バックグラウンド起動は最小化し、タスクバーボタンを維持します。
旧v1は別エンドポイントで維持。M3-C1では`--run-item GUID`による登録済み通常EXEの起動に対応し、引数・作業ディレクトリ・ウィンドウ状態を指定できます。
M3-C2aでは登録済み`.lnk`を参照し、通常EXEをリンク内の引数・作業ディレクトリ・表示状態で起動できます。設定の優先順位と制限は[docs/m3-c2a.md](docs/m3-c2a.md)を参照してください。
管理者実行、ショートカットのインポート・登録UI、URI、Steam、特殊フォルダー等の起動と、JumpListから任意の登録項目を選択するUIは未実装です。
設定の正本はsettings.jsonです。既存state.jsonは削除・更新しません。

詳細は[docs/m3-b.md](docs/m3-b.md)、手動手順は[docs/m3-b-smoke.md](docs/m3-b-smoke.md)を参照してください。
以下のM2章は履歴として残しています。M3-Bとの相違は上記文書を正本とします。

### M2 の機能

- WPF起動中（最小化中を含む）に、JumpCommand.exe --next / --prev から2グループを切り替えます。
- グループ0はメモ帳とエクスプローラー、グループ1はWindows PowerShellとコマンドプロンプトです。JumpTaskは対象EXEを直接指定します。
- 各グループに「前のグループ」「次のグループ」のヘルパー起動タスクを登録します。Recent/Frequent/CustomCategoryは使用しません。
- AppUserModelIDはAppIdentity.Idの単一定義です。ウィンドウ表示・JumpList登録前にプロセスへ設定します。
- Applyと拒否項目確認後にグループを確定・保存します。失敗時は旧状態を保持して復元を試み、IPCはFAILを返します。
- JumpCommandはWindowsサブシステムの実行ファイルです。コンソールの作成・接続、GUI、MessageBoxは使用しません。
- ヘルプと --version は、リダイレクトされた標準ハンドルがある場合にのみ出力します。
- WPF終了時はIPCをキャンセルし、処理タスクを待ってパイプを解放します。
- アイテム編集UI、.lnk/.url/Steamアイテム、権限昇格、トレイ、Peek、自動起動、M3は未実装です。
- 常駐は「WPFを起動したまま、必要に応じて最小化する」運用です。ウィンドウを閉じると終了します。

### 必要な開発環境

- Windows 11 x64、Visual Studio 2026
- .NET 10 SDK（global.jsonは10.0.100以上の.NET 10 feature bandを許容）
- 「.NETデスクトップ開発」「C++によるデスクトップ開発」
- MSVC v145 x64/x86、C++標準ヘッダー・ライブラリ、Windows 11 SDK
- Git、PowerShell 7系。初回NuGet復元にはネットワーク接続が必要です。

[MSVCの公式資料](https://learn.microsoft.com/en-us/cpp/overview/what-s-new-for-msvc?view=msvc-180)

### 構成

```text
JumpListLauncher.sln           Visual Studio用、全4プロジェクト
Launcher.Managed.sln           dotnet CLI用、C#の2プロジェクト
Directory.Build.props/targets  x64検証、ネイティブビルド・配置
src/Launcher/                  WPF UI、グループ処理、パイプ受信、ログ
src/JumpCommand/               WindowsサブシステムのWin32ヘルパー
tests/Launcher.Tests/           xUnit、ネイティブIPC連携、実WPFライフサイクル
tests/JumpCommand.Tests/        C++引数解析テスト
scripts/Build-Native.ps1        C++ビルド
scripts/Build.ps1               全体ビルド
scripts/Test.ps1                全体テスト
scripts/Export-ReviewDiff.ps1   一時Gitインデックスによる差分生成と検証
docs/architecture.md           役割と終了処理
docs/ipc-protocol.md           通信形式、ACL、期限、終了コード
docs/manual-verification.md    黒窓などの実機確認手順
scripts/Create-LauncherShortcut.ps1  正しいAppUserModelIDのショートカット生成
scripts/LauncherShortcut.cs          ショートカットCOM操作と読み戻し検証
docs/verification.md           M1/M2の検証結果・変更ファイル一覧
```

### 当時のビルド・テスト手順

クローンしたリポジトリのルートで PowerShell 7 を開きます。実行前に同じログオンセッションのLauncherを終了してください。IPCテストは製品のパイプ名を使用するため、既存の受信プロセスがあると失敗します。Debug/Releaseのテストは並行実行しないでください。

```powershell
.\scripts\Test.ps1 -Configuration Debug
.\scripts\Test.ps1 -Configuration Release

# ビルドだけ／ビルド済み成果物のテストだけ
.\scripts\Build.ps1 -Configuration Debug
.\scripts\Test.ps1 -Configuration Debug -NoBuild
```

Test.ps1はC++11ケースとC#62ケースを実行します。M1の44ケースを維持し、M2で29ケース追加しました。失敗をスキップや成功として扱いません。

内部ロジックのテストと実Shell登録テストを分けています。WpfLifecycleTestsとJumpListShellTestsの実WPF試験はExplorerが動作するWindowsデスクトップを必要とし、このアプリのJumpListを更新します。モック成功やApply成功を、メニューの実画面表示の証明とは扱いません。

### Visual Studio / MSBuild

JumpListLauncher.sln を開き、Debug/x64 または Release/x64 でビルドしてください。LauncherをスタートアッププロジェクトにしてF5で起動します。ソリューション構造と既存のJumpCommandへの依存関係は維持しています。

Developer PowerShell for VS 2026からも実行できます。

```powershell
msbuild JumpListLauncher.sln /restore /m /p:Configuration=Debug /p:Platform=x64
msbuild JumpListLauncher.sln /restore /m /p:Configuration=Release /p:Platform=x64
```

xUnitはテストエクスプローラーからも実行できます。C++のテストはTest.ps1またはartifacts/native/x64/<Configuration>/JumpCommand.Tests.exeで実行します。

### dotnet CLI

```powershell
dotnet build Launcher.Managed.sln -c Debug
dotnet test tests/Launcher.Tests/Launcher.Tests.csproj -c Debug --no-build
dotnet run --project src/Launcher/Launcher.csproj -c Debug --no-build
```

通常のdotnet buildでも、WPFのビルド前にBuild-Native.ps1を呼び、同じ構成の最新x64ヘルパーをビルドします。ネイティブビルド失敗はC#ビルドへ伝播します。全体のBuild.ps1はC++テストも先にビルドするため、重複ビルドを内部プロパティSkipNativeBuildで抑止します。このプロパティを通常の手動ビルドで指定する必要はありません。

C++を含む全体ソリューションを直接dotnet buildする運用は対象外です。Visual Studio MSBuildまたはBuild.ps1を使用してください。

### 出力先と動作確認

- C++: artifacts/native/x64/Debug または Release
- WPF: src/Launcher/bin/<Configuration>/net10.0-windows
- C#テスト: tests/Launcher.Tests/bin/<Configuration>/net10.0-windows
- 状態: %LOCALAPPDATA%/JumpListLauncher/state.json（groupは0または1）
- WPFログ: %LOCALAPPDATA%/JumpListLauncher/logs/ipc-<PID>.log
- ヘルパー計測ログ: 同じlogs以下のnative-<PID>.log

M1の出力先/logsにある既存ログは削除・上書きしていません。ファイルログを作成できない場合はTrace/Debug出力へ原因を記録します。保存値の破損・範囲外はグループ0へ戻し、保存失敗では動作中のグループを維持します。

実WPFテストはJUMPLIST_LAUNCHER_DATA_DIRECTORYという絶対パスの環境変数で保存先をartifacts以下へ分離します。通常利用では設定する必要はありません。

ビルド後、同じ構成のJumpCommand.exeをWPFとテストの出力先へ必ずコピーします。欠落時はビルドを失敗させます。x86は拒否し、C++の中間出力もx64と構成別に分離しています。

WPFを起動してから別のPowerShellで:

```powershell
$helper = Join-Path (Get-Location) 'src\Launcher\bin\Debug\net10.0-windows\JumpCommand.exe'
$commandProcess = Start-Process -FilePath $helper -ArgumentList '--next' -PassThru
$commandProcess.WaitForExit()
$commandProcess.ExitCode  # 成功時0
```

--prevでも同様です。WPFを閉じた後は終了コード3になります。2グループではNEXTとPREVIOUSの循環結果は同じですが、コマンド自体は別々に識別・記録しています。

### タスクバー・ショートカット・実画面確認

起動時の通常ウィンドウ表示は維持しました。ShowInTaskbar=trueで、標準の最小化・左クリック復元・閉じる操作を利用します。最小化中もJumpListを更新します。

正しいAppUserModelIDを持つ開発用ショートカットを生成できます。

```powershell
.\scripts\Create-LauncherShortcut.ps1 -Configuration Release
```

artifacts/shortcuts/Launcher.Release.lnkを作成し、対象EXEとAppUserModelIDを読み戻して検証します。既存ファイルは上書きせず、ピン留め・ピン解除は行いません。今回生成したDebug/Releaseショートカットはそのまま使えます。別名で生成する場合は-OutputPathで新しい絶対パスを指定してください。

ピン留めする場合はユーザー自身で生成ショートカットから操作してください。古いショートカットのIDが異なる場合は重複アイコンになり得ます。エージェントは既存ピンを変更しません。実際の右クリックメニュー、アプリ直接起動、更新反映、アイコン・日本語タイトル、黒窓、ピンの整合はdocs/manual-verification.mdのM2手順で確認してください。

### IPC成功と計測の意味

8バイトのIPC形式はM1のままです。M2のOKAYはApplyと拒否項目確認・状態確定までの成功で、Explorerの実画面反映や保存成功を保証する応答ではありません。応答喪失時の自動再送はありません。

WPFはDispatcher待機、Apply、受信から応答までをStopwatchで計測します。C++はwWinMain入口から送信開始までをQueryPerformanceCounterで計測します（Windowsローダーの時間は含みません）。プロセス間の日時を引き算していません。今回の最大実測はApply約64.5ms、受信から応答約131.5msで、既存の1000ms/1500ms期限は維持しています。実画面への反映時間は別途目視確認が必要です。

### review.diff

```powershell
.\scripts\Export-ReviewDiff.ps1
```

ルートのreview.diffを再生成し、サイズだけ表示します。内容の表示やハッシュ計算は行いません。

スクリプトはartifacts以下の一時Gitインデックスを使用します。

1. HEADがあればHEAD、コミット前なら空ツリーを基準にする。
2. git add -Aで変更・削除・未追跡ファイルを収集する。
3. git diff --cached --binary --output=review.diffで差分を出力する。
4. 一時インデックスを基準に戻し、git apply --check --cachedで妥当性を確認する。差分は適用しない。
5. 一時インデックスを削除し、GIT_INDEX_FILEを元に戻す。

通常のGitインデックスと作業ツリーは変更しません。bin、obj、artifacts、実行ファイル・DLL・PDB等の成果物は.gitignoreで除外します。commit / pushは実行していません。

</details>
