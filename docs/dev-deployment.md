# Dev のワンコマンド配備

## 普段の更新（Windows PowerShell 5.1 / PowerShell 7）

どちらでも同じ `.ps1` と引数を使用する。PowerShellの自動インストールは行わない。

### 候補作成：1コマンド

リポジトリで実行する。候補作成はCodexからも可能。ソースは指定commitだけをgit archiveで抽出し、
運用publishとは別の短い専用パスで正式Publish-Channel.ps1（native build・identity確認を含む）と
DevTransportSettingsTests / DirectChannelCompatibilityTestsの限定Unit/Mockテストを実行する。

```powershell
$candidate = & .\scripts\Prepare-DevCandidate.ps1 -Revision HEAD
```

戻り値は検証済み候補の絶対パス。revision、件数、EXE/DLL SHA256、Build/Tests/候補検証結果を表示する。
既定出力先はDocuments/Codex/JLLCの固有prepディレクトリ。変更する場合は短い絶対パスを指定する。

```powershell
$candidate = & .\scripts\Prepare-DevCandidate.ps1 -Revision 53b127304e2ffe23ba3cf8f7a11404175d463ea2 -OutputRoot C:\JLLC
```

ビルド入力へdirty/untrackedや既存publishを混ぜない。スクリプト自身や配備モジュールの改良が未commitでも、
製品ソースはRevisionの内容を使用する。SourceRevision、ログ・TRXのSHA256、実際の限定検証結果から
既存Candidate/1・DevWindowMessages/1のmetadataを生成し、既存候補validatorで全件検証する。
ビルド/テスト失敗時は有効Manifestを作らない。ログとpreparation-report.jsonを残す。
候補にあるPASSはこの限定範囲であり、実UI/Shell/IPCの実機PASSではない。

### 配備：Devを通常終了して1コマンド

通常WindowsでWin+Rから独立して開いたPowerShellを使う。Codexから実運用DryRun/配備は実行しない。
Codexで作った候補なら表示されたCandidatePathをこの端末で一度だけ `$candidate` に設定する。
未保存の編集を処理してDevを通常終了し、test scope/data overrideがないことを確認する。

```powershell
& .\scripts\Update-Dev.ps1 -CandidatePath $candidate -Deploy
$LASTEXITCODE
```

`-Deploy`明示時だけ、既存Invoke-DevDeploymentのDryRunがDRY_RUN_PASS・終了コード0なら、
そこで検証した同じ候補を固定して本配備へ進む。2回のレポート先をまとめて返す。
既存coreは本配備でも安全条件を再検証する。ファイル操作、backup、journal、復旧方式を追加していない。
失敗時は止まり、アプリは起動しない。成功時はRESULT: PASSまたはPASS_ALREADY_DEPLOYED・終了コード0を確認する。
詳細は表示されたdeployment-report.json、final-verification.jsonで確認する。

事前確認だけなら次を使う（フラグ省略時もDryRunのみ）。

```powershell
& .\scripts\Update-Dev.ps1 -CandidatePath $candidate -DryRun
```

候補パス省略時は従来どおりrepoのartifacts/deployment/Dev/candidatesを探索する。
厳密に1候補だけの場合に限り進む。Prepareの既定出力先はこの探索先と異なるため、戻り値を明示する。
更新日時による自動選択はしない。DryRunとDeployの同時指定は拒否する。

BLOCKED/FAILならReportのReasonを確認し、そのまま配備を続けない。親プロセス消失などでExplorer祖先を
確認できない場合は、Win+Rから新しいPowerShellを開く。安全チェックを省略して再実行しない。
Rollbackが必要なら配備履歴を確認し、ユーザーの明示承認後に既存コマンドを使う。

```powershell
& .\scripts\Deploy-Dev.ps1 -Rollback
```

Stableのpublish・設定・Shell登録は操作しない。強制終了、Shell再登録、Devの自動起動も行わない。
通常の配備は従来のDryRunと本配備の2コマンドからUpdate -Deployの1コマンドへ減る。
候補作成時の手動Manifest/件数/ハッシュ転記は不要になる。

## 従来の配備インターフェースと安全仕様


ビルド・テスト済み候補の検証から、完全backup、stage、publish切替、全件照合、失敗時の復旧までを
Windows PowerShell 5.1またはPowerShell 7（Windows）で実行する。途中の入力・承認・コマンド貼り付け往復はない。
Devの起動、正規Apply、Next/Previous/RunItem、製品ビルド・テスト、Stable配備は実行しない。

## 通常利用

先にDevを通常終了する。未保存変更の確認にはアプリ側で対応する。
通常WindowsのWin+Rなどから独立して開いたPowerShellで、リポジトリをカレントディレクトリにする。

```powershell
.\scripts\Deploy-Dev.ps1
```

Devが稼働中なら、ツールは終了要求を送らず終了コード31で停止する。
現在のアプリ終了経路はConfirmCloseが保存確認ダイアログを出し得る。正式な無対話終了IPCはないため、
状態を推測してWM_CLOSEを送ったり確認を迂回したりしない。製品改造で終了IPCを追加していない。
**事前の通常終了後に1回実行する方式**が今回の対応範囲。

成功時はRESULT: PASS（またはPASS_ALREADY_DEPLOYED）、DEV: NOT STARTED、レポート先を表示する。
Devはユーザーが既存Start Menuから起動する。起動後の動作確認は配備結果と別に扱う。
途中で条件が不明になれば質問を出さず停止する。理由と必要な事前条件を最終レポートから確認する。

```powershell
.\scripts\Deploy-Dev.ps1 -DryRun
.\scripts\Deploy-Dev.ps1 -CandidatePath 'C:\path\verified-package'
.\scripts\Deploy-Dev.ps1 -ReportPath 'C:\path\deployment-reports'
.\scripts\Deploy-Dev.ps1 -Rollback
```

CandidatePathは絶対パスの候補パッケージディレクトリ。ReportPathは実行ごとの固有フォルダーを作る親。
配布先を変更するオプションや環境変数によるテスト迂回は公開していない。
RollbackはCandidatePath/DryRunと併用しない。実環境の実行はCodexから行わない。

## 候補の用意（Codexのビルド・テスト工程）

既定探索先は `artifacts/deployment/Dev/candidates/*/deployment-candidate.json`。
該当パッケージが厳密に1個だけなら使う。0個/複数は停止し、更新日時では選ばない。
複数を保持する場合はCandidatePathを明示する。既存候補やバックアップを自動削除しない。

パッケージの構成：

```
verified-package/
  deployment-candidate.json
  validation-evidence.json
  publish/                         # ビルド済み出力のみ
    JumpListLauncher.Dev.exe
    JumpListLauncher.Dev.dll
    ...                            # runtime、helper、NavIcons、CRT、licenses等
```

manifestの例（Files/Directoriesは実出力の全件から生成し、件数を419などに固定しない）：

```json
{
  "Schema": "JumpListLauncher.Dev.Candidate/1",
  "Channel": "Dev",
  "AppUserModelID": "JumpListLauncher.Win11.Dev",
  "Validation": {
    "Status": "PASS",
    "Build": "PASS",
    "Tests": "PASS",
    "EvidenceSHA256": "validation-evidence.jsonのSHA256"
  },
  "Directories": ["licenses"],
  "Files": [{"Path": "JumpListLauncher.Dev.exe", "Size": 0, "SHA256": "実ファイルのSHA256"}]
}
```

validation-evidence.jsonには以下の必須項目を持たせる。

```json
{
  "Scope": "Product",
  "Channel": "Dev",
  "Build": "PASS",
  "Tests": "PASS",
  "CapturedAt": "実際の検証完了日時",
  "SourceRevision": "実際のHEADとdirty snapshotの識別",
  "BuildReport": "検証報告への参照"
}
```

上記例の0や説明文は雛形であり、配備可能なmanifestではない。Codexが実ビルド・テスト結果と
全出力のサイズ/SHA256/ディレクトリを保存する。未検証候補にPASSを付けない。
ツール内でBuild/Testsを実行してPASSを生成することはない。
テスト用Scope: Fixtureは本番で受理しない。これは同じユーザーの検証記録を束ねる仕組みであり、
署名による第三者認証ではない。候補・証拠が改変された疑いがあれば再検証する。

例のパッケージ生成はビルド出力先を最初からpublish/にすると余分なコピーを避けられる。
既存の旧形式candidate-files.jsonだけのフォルダーは、そのまま今回の形式として信用しない。
ツールはapphostのx64 PE/Dev DLL参照と、DLLのDev用AssemblyMetadataシリアライズ値も読み取り確認する。
Stable成果物、重複、絶対/親ディレクトリ/ADSパス、欠落、余分なファイル、全ハッシュ不一致を拒否する。

## 安全条件とバックアップ

運用先はリポジトリの `artifacts/Dev/Release/publish` に固定。Stable、設定、リンクと重なる候補を拒否する。
独立Explorer祖先、NO_PACKAGE、ユーザー、所有者/ACL、reparse不在、ハンドルの最終実体パスを検証する。
NO_PACKAGEだけで物理パス同一と判断しない。データoverride/test scope使用中は停止する。
管理者昇格、権限取得、プロセス強制終了、Shell/COM/レジストリ操作はない。

排他はDev運用先のハッシュに対応するGlobal名前付きMutexで即時取得する。別の配備が所有していれば
待機せず停止する。abandoned状態では記録・実ファイル監査を行い、未完了記録を無視して進めない。
ロックファイルの存在だけに依存しない。

backup方式を比較し、Cを採用した。

| 方式 | 特徴 |
|---|---|
| A 完全backupのみ | 全件復旧できるが、切替時の旧ファイルも別途保全したい |
| B previousと設定backup | 容量を減らせるが、唯一の旧publishが破損した場合の余裕が小さい |
| C 完全backupとprevious | 容量は使うが、独立した検証済みコピーと旧実体を保持できる |

毎回 `ユーザープロファイル/JLLB/日時-GUID` を新規作成する。ユーザー/SYSTEMの私有ACLを設定し、
旧publish全体と、存在するsettings/bak/state/marker/既存Start Menuリンクをコピー・全件検証する。
不在も記録する。設定本文を共有レポートへ出さない。過去backupは削除・上書きしない。
stage+完全backup+メタデータ余裕64MiBの必要容量をボリューム別に計算し、不足時は停止する。

候補は同じDev親ディレクトリの固有名stageへコピーして全件照合する。旧publishを固有名previousへrenameし、
stageを元の運用パスへrenameする。二段階rename全体が原子的とは扱わない。
切替前と各検証でDev停止を再確認し、EXE/DLLを排他的に開けなければ切り替えない。
設定、marker、リンク、AUMID、CLSIDは変更しない。Stable配布物と設定の前後ハッシュも照合する。
全生成ファイルのパス長は240文字未満とし、過去の長パス問題を避ける。

## journalと復旧

JLLB/deploy-records/GUIDに旧/新tree、固定役割パス、backup、親transactionを保存する。
各成功イベントをFlush(true)付きjournal.jsonlへ追記し、最後にcompletion.jsonを新規作成する。
PREFLIGHT_OK、DEV_STOPPED、BACKUP_VERIFIED、STAGE_VERIFIED、OLD_RENAMED、NEW_ACTIVATED、
NEW_VERIFIED、COMPLETEDなどを記録。各イベントのId/種類とcompletionの整合を検証する。
終了マーカーだけでなく現物の全tree/backupハッシュを使用する。

未完了recordがあれば通常配備は停止する。Rollbackは一意な未完了record、または親子関係から
決定できる直近の有効な配備を選ぶ。複数枝は停止し、時刻で決めない。
切替中の捕捉可能な失敗は、Dev停止・旧版整合が確認できれば自動復旧する。
候補を保全して検証済み旧publishを元パスへ戻す。設定/marker/リンクを過去値へ巻き戻さず、Devも起動しない。
プロセス停止や物理パスが不明、復旧に失敗などの場合はRECOVERY_REQUIREDで停止する。
無条件の再実行や手動フォルダー削除でjournalを消さず、最終reportを確認する。

## DryRun・レポート・終了コード

DryRunは検証・予定差分・容量計算・Dev状態読取りだけを行う。Dev終了要求、backupコピー、stage、rename、
状態record作成、設定/Shell変更はしない。実行記録の新しいreportフォルダーと一時Mutexのみを使用する。
通常実行と同様に通常Windowsから使う。Codexから実運用に対するDryRunも実行しない。

各実行にdeployment-report.json/md、deployment-journal.json、candidate/backup/final-verification.jsonを保存する。
rollbackした場合はrollback-result.jsonも保存する。失敗工程・理由・実件数・所要時間を記録する。
環境/物理パス自体が安全確認できない早期停止では、危険な保存先へ無理にreportを書かずコンソールへ理由を出す。

| 終了コード | 意味 |
|---|---|
| 0 | PASS / 同一候補配置済み / DryRun PASS |
| 10 | 環境・パス・記録等の安全停止 |
| 11 | 候補・証拠・一意性の不備 |
| 20 | ROLLED_BACK。明示rollback成功でも非0 |
| 30 | 配備前チェック、backup/stage/切替前で停止 |
| 31 | Dev稼働中。次回実行前に通常終了が必要 |
| 32 | 同時配備中 |
| 40 | 復旧/報告永続化の問題、未完了記録。報告確認が必要 |

配備直後には自動起動せず停止する。ユーザーが通常起動してからのJumpList/受信HWND検証は別工程。
今回の実装検証は専用JLLT隔離ディレクトリ・ダミープロセスのみで行い、実Devへの配備は行っていない。
