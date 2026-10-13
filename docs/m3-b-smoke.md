# M3-B Windows 11手動スモーク（未実施）

2026-10-13。以下はユーザー実施用です。自動テストを目視PASSにはしません。
同じAppUserModelIDのJumpList登録が更新され、既存ピンのメニューにも影響します。
ピン留め/解除はユーザーが判断してください。他のLauncherを正常終了し、構成を同時起動しません。
エージェントはピン、Explorer、レジストリを変更していません。

## 隔離設定での直接ヘルパー試験

リポジトリ直下のPowerShellで実行します。実ユーザーの設定を削除・破損させません。

```powershell
$m3bRoot = (Get-Location).Path
$m3bDirectory = Join-Path $m3bRoot ('artifacts\manual-m3-b-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $m3bDirectory | Out-Null
$m3bPreviousDirectory = [Environment]::GetEnvironmentVariable('JUMPLIST_LAUNCHER_DATA_DIRECTORY', 'Process')
$env:JUMPLIST_LAUNCHER_DATA_DIRECTORY = $m3bDirectory
$m3bLauncher = Join-Path $m3bRoot 'src\Launcher\bin\Release\net10.0-windows\Launcher.exe'
$m3bHelper = Join-Path $m3bRoot 'src\Launcher\bin\Release\net10.0-windows\JumpCommand.exe'
Start-Process -FilePath $m3bLauncher
```

1. 通常起動でWPFとタスクバーボタンが見える。
2. 実行中のアイコンを右クリックし、既存の標準JumpListが見える。
3. NEXT/PREVが成立する。メニューを閉じて開き直し、本体表示との一致を確認。
4. WPFを最小化する。
5. 最小化中もNEXT/PREVが成立し、勝手に復元されない。
6. WPFを正常終了する。
7. 下記でJumpCommand --nextを直接実行し、終了コード0を確認する。
8. WPFが最小化状態で自動起動し、タスクバーボタンが維持される。
9. ヘルパーの黒窓・余分な設定画面が出ない。
10. 新しいipc-PID.logにNextGroupとJumpList committedが各1回だけ記録され、元のNEXTが1回だけ処理される。
11. WPFを正常終了する。
12. 下記のNEXT/PREVヘルパー同時起動を実行する。
13. 新しいWPFログ/プロセスが1つだけで、各要求が1回ずつ処理される。
14. 再度WPFを終了して通常起動し、表示、IPC、設定の復元が正常。
15. 登録済みメモ帳等をJumpListから直接起動できる。通常アプリ自身のコンソールはヘルパーの黒窓とは区別する。

```powershell
$m3bCommand = Start-Process -FilePath $m3bHelper -ArgumentList '--next' -PassThru
$m3bCommand.WaitForExit()
$m3bCommand.ExitCode

# 項目11で本体を終了してから実行する
$m3bNext = Start-Process -FilePath $m3bHelper -ArgumentList '--next' -PassThru
$m3bPrev = Start-Process -FilePath $m3bHelper -ArgumentList '--prev' -PassThru
$m3bNext.WaitForExit()
$m3bPrev.WaitForExit()
$m3bNext.ExitCode
$m3bPrev.ExitCode
```

GUIの黒窓確認をするので、この手動Start-Processでは表示を隠していません。
右クリックから起動されたヘルパーはExplorerの環境を継承するため、
本体停止中の右クリック復旧と、ここで隔離環境から直接起動する試験は区別します。

## ピン留めありのJumpList復旧（別項目・未実施）

固定ショートカットを必要なら既存Create-LauncherShortcut.ps1で作り、ユーザーがピン留めします。
既存ショートカットを上書きせず、古いピンの扱いもユーザーが判断します。
本体を終了し、ピンを右クリック→NEXT/PREV→最小化起動→要求1回の順で確認します。

**Explorerからの復旧は通常のLOCALAPPDATA設定を使います。** PowerShellの隔離変数は継承されません。
この項目では通常設定のActiveGroupIdが変更・保存されることを理解し、必要なら設定を先にコピーして保管します。
設定の削除/破損、レジストリ変更は不要です。ピン留めなしの直接ヘルパー試験をこの項目のPASSにしません。

## 終了と結果記録

起動した本体・確認用アプリを閉じた後、PowerShellの環境変数を元に戻します。

```powershell
[Environment]::SetEnvironmentVariable('JUMPLIST_LAUNCHER_DATA_DIRECTORY', $m3bPreviousDirectory, 'Process')
```

確認日、Windows版/ビルド、Debug/Release、ピン留めあり/なし、各項目のPASS/FAIL/未実施とログ保存先を記録します。
M3-Aの手動PASSはM3-Bの結果として転記しません。外部レビュー後、必要な修正と実機確認を経て正式PASSを判断します。
