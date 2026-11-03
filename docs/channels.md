# Stable / Dev の利用とビルド

同じソースから `LauncherChannel=Stable|Dev` をコンパイルする。既定は Dev。
Debug/Release は別の指定であり、通常の引数・環境変数でチャンネルは変更できない。
未知の値・大小文字違いはビルドエラーになる。

| 項目 | Stable | Dev |
|---|---|---|
| 表示名 | JumpList Launcher | JumpList Launcher Dev |
| EXE | JumpListLauncher.exe | JumpListLauncher.Dev.exe |
| AUMID | JumpListLauncher.Win11 | JumpListLauncher.Win11.Dev |
| identity prefix (P) | JumpListLauncher | JumpListLauncher.Dev |
| データ | %LOCALAPPDATA%\JumpListLauncher | %LOCALAPPDATA%\JumpListLauncher.Dev |
| ショートカット | JumpList Launcher.lnk | JumpList Launcher Dev.lnk |
| Release 配布先 | artifacts/Stable/Release/publish | artifacts/Dev/Release/publish |

両者の設定は各データディレクトリの `settings.json`、バックアップは `.bak`、
一時保存ファイルも同じディレクトリ。IPC/Native のログはその下の `logs`。
Dev の初回起動は Dev 内だけで初期設定を生成し、Stable から読み込み・コピーしない。
Stable の既存 AUMID、設定ディレクトリ、IPC 名の互換性を維持している。

SID と session を用いた識別子は次のとおり。名前付きパイプは `\\.\pipe\` が前に付く。

| 項目 | フォーマット |
|---|---|
| IPC v1 | P.v1.SID.session-session |
| IPC v2 | P.SID.session.v2 |
| 単一起動 Mutex | Local\P.SID.session.instance |
| Native 起動ゲート | Local\P.SID.session.startup |

値の定義元は `Launcher.Channels.props`。C# の AssemblyMetadata と Native の生成ヘッダーが
同じ定義を使用し、C# 側では AppIdentity を経由する。Stable の JumpTask ナビゲーションは
配布先内の `JumpCommand.exe` を参照する。Dev の Next/Previous のみ `JumpNavAsm.exe` の
`n` / `p` 引数を使用し、Dev 専用のメッセージウィンドウへ非同期通知する。
RunItem は両チャンネルとも従来の `JumpCommand.exe` を使用し、同梱 CRT も保持する。
旧 helper が起動する EXE 名もビルド時に固定する。
既存のアプリ直接起動タスクは従来どおりで、今回データ仕様を変更していない。
受信口とビルド・検証境界は [Dev MASM ナビゲーション](dev-asm-navigation.md) を参照する。

## ビルドと発行

リポジトリルートで実行。開発には .NET 10 SDK と VS 2026 の x64 C++ ツールが必要。
配布先の利用者には開発 SDK は不要。

```powershell
powershell -NoProfile -File scripts/Build.ps1 -LauncherChannel Stable -Configuration Debug
powershell -NoProfile -File scripts/Build.ps1 -LauncherChannel Stable -Configuration Release
powershell -NoProfile -File scripts/Build.ps1 -LauncherChannel Dev -Configuration Debug
powershell -NoProfile -File scripts/Build.ps1 -LauncherChannel Dev -Configuration Release
powershell -NoProfile -File scripts/Publish-Channel.ps1 -LauncherChannel Stable
powershell -NoProfile -File scripts/Publish-Channel.ps1 -LauncherChannel Dev
```

発行は Release / win-x64 / Self-contained。各 publish フォルダーを丸ごと別ディレクトリへ配置する。
helper、.NET/WindowsDesktop Runtime、app-local Release VC++ CRT、licenses を同梱する。
Stable と Dev のフォルダーを結合しない。Debug/Release の中間・実行出力もチャンネル別。
旧ビルド出力は自動削除しない。

## 同時起動

```powershell
Start-Process artifacts/Stable/Release/publish/JumpListLauncher.exe
Start-Process artifacts/Dev/Release/publish/JumpListLauncher.Dev.exe
```

通常の Stable 起動は既存データを使用し、その AUMID の JumpList を更新する。
Dev は初期状態では設定 UI と IPC のみ動作し、JumpList を登録・更新しない。
同じチャンネルの二度目の起動は既存 IPC v2 で同じチャンネルのウィンドウを表示する。

テスト時は、起動前に次の値を同じ PowerShell プロセス内で設定できる。

```powershell
$env:JUMPLIST_LAUNCHER_TEST_SCOPE = [guid]::NewGuid().ToString('N')
# 上記二つの Start-Process を実行する
```

32 桁の GUID に対応する `%TEMP%\JumpListLauncher-Channels\GUID\Stable|Dev` だけを使い、
IPC/Mutex の prefix に `.test-GUID` を追加する。このモードは両チャンネルとも Shell 操作を無効にする。
テスト後はアプリを終了し `Remove-Item Env:JUMPLIST_LAUNCHER_TEST_SCOPE` を実行して通常利用へ戻す。
これはテスト用の隔離であり、チャンネル切替ではない。Native にも同じ値が継承される。

従来の `JUMPLIST_LAUNCHER_DATA_DIRECTORY` は Stable 専用。
Dev は `JUMPLIST_LAUNCHER_DEV_DATA_DIRECTORY` の下の `Dev` を使う。
相対パス、相手チャンネルの既定データ配下、reparse point を通る通常データパスは拒否する。
通常利用では両 override を未設定にする。

## Shell 登録・解除

Dev を閉じ、配置先を確定してから明示的に実行する。

```powershell
powershell -NoProfile -File scripts/Set-DevShell.ps1 -Action Register -ExecutablePath artifacts/Dev/Release/publish/JumpListLauncher.Dev.exe
# その Dev EXE を起動すると Dev AUMID の JumpList を更新する
# Dev を終了してから解除
powershell -NoProfile -File scripts/Set-DevShell.ps1 -Action Unregister -ExecutablePath artifacts/Dev/Release/publish/JumpListLauncher.Dev.exe
```

登録は現在ユーザーの Programs フォルダーの Dev 専用 .lnk と Dev データ内の marker のみ。
COM でリンク先と AUMID を照合する。別 EXE の既存リンク/marker を上書きせず、Stable EXE は拒否する。
解除は Dev AUMID の JumpList を空にしてから Dev の marker とリンクだけを削除する。
設定とログは残す。ピン留め・ピン解除や Stable 登録の変更は行わない。
別の配置先へ移動する場合は古い Dev を解除してから新しい Dev を登録する。
隔離モードでの .lnk テストは Dev の一時データ内のみ許可し、実 JumpList の削除は行わない。

Stable の新規ショートカットが必要な場合は、既存リンクを残して明示的に生成する。

```powershell
powershell -NoProfile -File scripts/Create-LauncherShortcut.ps1 -LauncherChannel Stable -ExecutablePath artifacts/Stable/Release/publish/JumpListLauncher.exe
```

既定の生成先は artifacts/shortcuts/Stable/Release。実際の配置・ピン留めは利用者が行う。
旧 `Launcher.exe` を参照する手動作成リンクは、利用者が新 EXE に向けて再作成する必要がある。
将来のインストーラーは配置先、製品/アンインストール ID、ショートカット、更新元、
データ削除対象も分ける必要がある。今回インストーラーや自動移行は追加していない。

## 検証境界

4 通りのビルド、両 Self-contained 発行、チャンネル別の設定/IPC/Mutex、
同時起動、同一チャンネル通知、双方の Native helper の起動復旧を隔離環境で確認した。
純正 Fluent の画面表示と Dev のテーマ切替を実機で確認した。
190 件の関連 managed テストを各チャンネルで実行。Native は各チャンネル/構成で 38 件。
追加で、既存の Native v2 negotiation 統合テスト 1 件を各チャンネルの test scope 内で実行した。
P2b-A と凍結中の `scripts/Test.ps1` は変更・実行していないため、今回の検証には直接
`dotnet test` と `artifacts/native/CHANNEL/x64/CONFIGURATION/JumpCommand.Tests.exe` を使った。
同じ関連テストの再実行には、小さなラッパー `scripts/Test-Channel.ps1` を使える。
元の Test.ps1 は旧 Native 出力先を参照するため、この作業では使用しない。

```powershell
powershell -NoProfile -File scripts/Test-Channel.ps1 -LauncherChannel Stable -Configuration Release
powershell -NoProfile -File scripts/Test-Channel.ps1 -LauncherChannel Dev -Configuration Release
```

Dev の .lnk 登録・重複登録・解除は一時ディレクトリで実施し、Stable の代用リンクと
設定を保持することを確認した。実ユーザーの Start Menu、JumpList の登録・削除、
タスクバーのピン留めと表示、クリーン Windows での実行は未確認。
実 JumpList の分離は AUMID と呼出し先の実装/テストダブルによる確認までであり、
実 Shell で PASS と判定していない。利用者が上記登録手順後に確認する必要がある。
旧実機テストの EXE 名・出力先・Dev override のパスと二重起動後の期待値も合わせたが、
その実機テスト群全体は再実行していない。

## DevのJumpList方式を保存する（LauncherDirect）

Dev画面下部の「JumpList起動方式」でMASM／LauncherDirectを選び、上部の「保存」でグループ・アイテムとまとめて確定する。「変更を戻す」では未保存の選択も取り消す。選択だけではShell更新を行わず、保存後に既存の更新処理を使う。Shell更新失敗時は設定保存と更新失敗を分けて表示する。次回起動も保存した方式を使う。

Dev専用settings.jsonのappSettings.devJumpListTransportにMasmまたはLauncherDirectを保存する。項目なしはMASM。既存グループ・アイテムとschemaVersion=1を維持する。未知の値・型はMASMとして扱い、この項目だけを理由に起動を止めない。

JLL_DEV_JUMPLIST_TRANSPORTはプロセス内の上書きとして残す。未設定なら保存値、保存値なしならMASM。有効値はMasm／LauncherDirectで大文字小文字を区別する。不正な上書き値は無視し、有効な保存値へフォールバックする。保存値も未設定または不正ならMASMを使用する。上書きによって保存値は変更しない。UIに現在の有効方式と上書きの有無を表示する。

Directは稼働中Dev本体への--next／--previous／--run-item GUID_Nを使用する。方式選択はコマンド受信の許可条件ではないため、古いDirect taskも受信処理へ到達できる。MASM helperは保持する。Stableには設定項目・選択UI・Direct設定処理を含めず、既存C++ helperと既存設定形式を維持する。
