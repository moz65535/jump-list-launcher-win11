# M3-A-R1 手動スモーク（2026-10-13 ユーザー確認全件PASS）

旧 WPF PoC の開発履歴です。現行の Avalonia General は [ルート README](../README.md) を参照してください。

## ユーザーによる実機確認結果

2026-10-13、ユーザーより確認項目1～10すべてPASSとの報告を受領しました。
エージェントの目視確認ではなく、ユーザーによる実機確認の記録です。

| 確認条件 | ユーザー報告 |
|---|---|
| エディション | Windows 11 Pro |
| バージョン | 26H2 |
| インストール日 | 2025-09-08 |
| OSビルド | 26300.9457 |
| エクスペリエンス | Windows 機能エクスペリエンス パック 1000.26100.360.0 |
| ピン留め | なし |
| 手動スモーク項目1～10 | 全件PASS |

ピン留めありの確認結果は含みません。初回コミットは別途の明示的指示を待ちます。

2026-10-13 / Windows 11 / Release x64。以下はユーザーが実施する手順です。
自動テスト成功を手動PASSとして扱いません。

## 実行前の注意と隔離起動

同じAppUserModelIDのJumpList登録内容が更新されるため、既存のランチャーや
ピン留めアイコンのメニューも影響を受ける可能性があります。設定の隔離だけで
Shellの登録は隔離できません。この手順ではピン留め/解除を行いません。
他のLauncherが動作中なら先に正常終了し、Debug/Releaseを同時起動しないでください。

実ユーザーのsettings.json/state.jsonは触らず、専用ディレクトリに旧M2状態を
用意して移行を確認します。クローンしたリポジトリのルートで次を PowerShell 7 で実行し、このウィンドウを残します。

```powershell
$m3R1SmokeData = Join-Path (Get-Location).Path ('artifacts\manual-m3-a-r1-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $m3R1SmokeData | Out-Null
$m3R1SmokeLegacy = Join-Path $m3R1SmokeData 'state.json'
[IO.File]::WriteAllText($m3R1SmokeLegacy, '{"group":1}', [Text.UTF8Encoding]::new($false))
$m3R1PreviousOverride = [Environment]::GetEnvironmentVariable('JUMPLIST_LAUNCHER_DATA_DIRECTORY', 'Process')
$env:JUMPLIST_LAUNCHER_DATA_DIRECTORY = $m3R1SmokeData
$m3R1SmokeExe = Join-Path (Get-Location).Path 'src\Launcher\bin\Release\net10.0-windows\Launcher.exe'
Start-Process -FilePath $m3R1SmokeExe
$m3R1SmokeData
```

環境変数はこのPowerShellと子プロセスだけに設定し、Windows全体には登録しません。
GUIアプリを起動するので、このStart-Processは表示を隠しません。

## 確認する10項目

1. **本体起動**: WPFが起動し、初期表示がグループ1である。旧状態からの移行を確認。
2. **タスクバー**: ランチャーのボタン/アイコンが表示される。
3. **右クリック**: Windows標準JumpListが開く。グループ1のPowerShell、コマンドプロンプト、前/次のグループを確認。
4. **通常アプリ**: PowerShellを選んでWindows PowerShellが開く。通常アプリのコンソールは正常。確認後はそのアプリを閉じる。
5. **NEXT**: 次のグループを選び、メニューを閉じて再度右クリックする。グループ0のメモ帳/エクスプローラーに変わる。
6. **PREV**: 前のグループを選び、再度開いたメニューと本体表示がグループ1に戻る。
7. **最小化中**: 本体を最小化してNEXT→PREVを操作する。切り替えは成立し、本体は勝手に復元されない。左クリックで復元するとグループ1。
8. **再起動復元**: NEXTでグループ0にし、WPFを閉じる。同じPowerShellで`Start-Process -FilePath $m3R1SmokeExe`を実行する。本体表示と開き直したJumpListがグループ0。
9. **新設定保存**: 下記でsettings.jsonの生成、schemaVersion=1、activeGroupIdがグループ0のIDであることを確認。切り替え後はsettings.json.bakも存在する。
10. **旧状態保護**: 下記の旧状態確認がTrue。state.jsonは初期のgroup=1のまま、新しい選択0で上書きされていない。

```powershell
$m3R1SavedSettings = Get-Content -LiteralPath (Join-Path $m3R1SmokeData 'settings.json') -Raw | ConvertFrom-Json
$m3R1SavedSettings.schemaVersion
$m3R1SavedSettings.groups | Format-Table id,name,order,enabled
$m3R1SavedSettings.activeGroupId
Test-Path -LiteralPath (Join-Path $m3R1SmokeData 'settings.json.bak')
[IO.File]::ReadAllText($m3R1SmokeLegacy) -ceq '{"group":1}'
```

見え方はWindowsの設定に依存します。Apply成功だけでメニュー表示をPASSにしないでください。
NEXT/PREVのヘルパーの黒窓・余分なGUI、本体とメニューの食い違いがないことも記録します。

## 終了・記録

起動したWPFと確認用アプリを正常終了した後、同じPowerShellで環境変数を元に戻します。
設定・ログは調査用に残して構いません。実ユーザーの設定削除や破損試験は不要です。

```powershell
[Environment]::SetEnvironmentVariable('JUMPLIST_LAUNCHER_DATA_DIRECTORY', $m3R1PreviousOverride, 'Process')
```

確認日、Windowsのバージョン、Release、ピン留め有無、項目1～10のPASS/FAIL/未実施、
問題時の画面表示と`$m3R1SmokeData\logs`の該当ログを記録してください。
失敗があればその項目をFAILとして、外部レビューと合わせて正式PASSを保留します。

M3-A正式PASSとユーザーの明示的な指示の後に予定する初回コミットメッセージ:

`feat: establish JumpList Launcher baseline through M3-A`

この手順にはgit add/commit/pushを含めていません。
