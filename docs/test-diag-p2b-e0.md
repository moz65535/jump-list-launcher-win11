# TEST-DIAG-P2b-E0：異常終了・ハング・ログ耐久性 Architecture Resolution

2026-10-16 JST。設計案。実装・正式全回帰・commit/pushは行わない。
開始基準：master / `35f9e7b9f7e2805bb90d37b219ff8b1016e5e554`。
外部レビュー前の **TEST-DIAG-P2b-E0 PASS candidate** とするための設計書。
ここで「現状」は上記HEADのコード、「提案」は将来のP2bを指す。

## 1. 目的と保護境界

子プロセス非ゼロ終了、クラッシュ、強制終了、ハング、親死亡、保存障害を観測事実で区別し、
P2aの正常系とP0/P1の契約を保ったまま、小さく実装・レビューできる形にする。
製品コード、実テストランナー、D1の5ファイル、P2aの確定3ファイルをE0では変更しない。
通常設定、Shell登録、IPC、Launcher/Explorer/既存dotnetの操作はしない。
追加パッケージ、ログ自動削除、ローテーション、保持期限、一般目的の実行基盤は対象外。

開始時git statusはD1のtracked変更2件、untracked D1 3件と既存レビュー差分6件のみ。
インデックス空。設計書は開始時に不存在だった。
通常設定は `src/Launcher/AppDataPaths.cs:8-20`、`JsonSettingsStore.cs:38-42`、
`GroupStateStore.cs:8` から `%LOCALAPPDATA%/JumpListLauncher/` の
settings.json / settings.json.bak / state.json と確認した。
環境変数 `JUMPLIST_LAUNCHER_DATA_DIRECTORY` がある場合はその絶対パスも保護対象。
全trackedファイル、D1、既存差分、artifacts、過去P2aのwork/outputs、通常設定の存在・サイズ・
SHA256と開始git状態は、リポジトリ外の今回work/p2b-e0/baseline.jsonで採取する。
既存review.diffの内容は読まない。今回指示に従いハッシュ・サイズだけを扱う。

## 2. P2aの確定基準と証拠の優先順

確定コミットは `test: persist isolated native and managed run logs`。
`docs/test-diag-p2a.md` はBLOCKEDからR4 PASS candidateまでの経過を含み、冒頭だけを最終判定に使えない。
最終確定の根拠は以下の外部保存証拠とHEAD、現在の実コードの照合である。

証拠基点：`C:/Users/PC_User/Documents/Codex/2026-10-15/files-pasted-by-the-user-test-2/outputs/test-diag-p2a-final/`。

| 保存証拠 | 確認した事実（E0での再実行結果ではない） |
|---|---|
| report.md / final-summary.json | FINAL PASS / COMMITTED、指定コミット、3ファイル限定、pushなし |
| regression-summary.json / real-Debug / real-Release | Native各38、Managed各684、各終了0、P0のTRX整合、START/PASS/FAIL各38/38/0 |
| report.md / 診断summary | PS5.1/7 All各81、P0各84、PS7のP1 64 PASS |
| preservation-final.json / baseline.json | D1・設定・差分保護、以前の証拠2730ファイル保護という前工程の記録 |
| shell-restore-summary.json / report.md | グループ1復元、accepted=4/rejected=0という前工程の記録 |

現在の実runはDebug `399f1e64578a491dba18f38d01e8ddfc`、Release `694d17be20f44309bfe1eefe48baef81`。
`artifacts/test-runs/<Configuration>/<RunId>/run.json` を読み、schemaVersion=1、3状態Passed、
終了コード各0、Managed684件を確認した。全体の開始終了差は約98.018秒／77.157秒。
これはビルドなしの1回ずつの全体時間であり、Native/Managed別時間・負荷分布・最大値ではない。
既定タイムアウトの安全性を証明しない。E0では全回帰を再実行しない。

## 3. 現状のプロセス実行構造

以下の行番号は開始HEADのもの。E0でこれらのファイルは変更しない。

| コード根拠 | 現状 |
|---|---|
| scripts/Test.ps1:1-4 | CLIはConfiguration（Debug/Release）とNoBuildだけ |
| 同:9-25 | Initialize-TestCaptureが埋込C#をAdd-Type。既存TestRunCaptureV1型があれば再定義しない。ReplaceRecordはC#内でFile.Replace(sourcePath,destinationPath,null) |
| 同:17-21 | TestRunCaptureResultV1のpublic fieldはnullable int ExitCode、string StartError、string LogError |
| 同:57-79 | Run(string executable, string[] args, string directory, string stdout, string stderr)が上記結果型を返す |
| 同:26-36,63-68 | QuoteでWindows引数引用。UseShellExecute=false、CreateNoWindow=true、WorkingDirectory指定、stdout/stderrリダイレクト |
| 同:69-70 | Start失敗/falseを捕捉しStartErrorを返す。ExitCodeはnull |
| 同:71-77 | Task.Runを2本開始、Process.WaitForExit()無期限、ExitCode読取、Task.WaitAll無期限、各ResultのエラーをLogErrorへ |
| 同:128-160 | 任意Build→Native EXE→成功ならdotnet test。Native失敗ならManagedへ進まない |
| 同:153-158 | Get-Command Applicationの先頭1件、Sourceの空・絶対パス・存在検査。Process.Startの対象は単一フルパス |
| scripts/Build.ps1:8-10 | Build-Nativeとdotnet build。ビルド待機自体にP2bの工程タイムアウトは適用しない案 |

Nativeは `artifacts/native/x64/<Configuration>/JumpCommand.Tests.exe`、引数なし。
Managedはdotnetに `test tests/Launcher.Tests/Launcher.Tests.csproj -c <Configuration> --no-build --no-restore --nologo`
と実行ごとのresults-directory / `trx;LogFileName=managed.trx` を渡す。
ProcessオブジェクトはRun内だけに保持する。PID、作成日時、ハンドル、親子所有関係をrun.jsonに保存しない。
Kill、Watchdog、終了後のパイプ期限、実行期限は現状存在しない。

## 4. 現状のstdout/stderr保存と限界

根拠：Test.ps1:38-55,60-61,71-77,121-123。
開始時に4ファイルをCreateNew/Write/FileShare.Readで予約して閉じる。
Runで対象2ファイルをFileMode.Open/FileAccess.Write/FileShare.Readで開く。Appendではない。
新規予約済み空ファイルを前提として先頭から書く。既存履歴への追記・再利用ではない。
各PumpはBaseStreamから8192 byteバッファへ同期Readし、受け取ったバイトをそのままWriteしてFlush()する。
テキストの再エンコードや行単位切断はしない。同一ストリームの順序は保つがstdout/stderr間の全順序はない。

Write/Flushの例外後はそのストリームへの再書込をやめ、Readを継続して子の詰まりを避ける。
Read例外もエラー文字列にする。finallyでsource.Dispose、destination.Disposeを行う。
source.Dispose自体の例外は捕捉しておらず、Task fault→WaitAll例外になり得る。
FileStreamオープン例外、待機例外、ExitCode読取例外、Task生成・待機例外もStartErrorには変換されない。
Runのreturnまで到達しない例外では、C#内で取得済みでも呼出元へのExitCode代入前でnullのままになり得る。
RunのusingとPumpの双方が出力ストリームをDisposeする構造は、将来途中returnへ変える際に競合を生む。

子終了後も2つのPumpのEOFを待つので、通常は残留出力を回収してから返る。
子孫がパイプの書込ハンドルを保持すれば子本体が終了してもEOFにならずTask.WaitAllで止まる。
大量両ストリームは並行排出されるが、ディスクI/Oの停止まで解決する方式ではない。
保存済みログと子のユーザー空間バッファ・パイプ内未回収データ・OSキャッシュは区別する。

## 5. 現状のrun.json全フィールドと更新

根拠：Test.ps1:84-92,101-123,132-172,175-194。

| フィールド群 | 現状の型・意味 |
|---|---|
| schemaVersion / runId / configuration | 1 / GUID N文字列 / DebugかRelease |
| startedAtUtc / finishedAtUtc | UTC ISO 8601文字列 / 初期null、最終化時の親の時刻。子の正確な死亡時刻ではない |
| overallStatus | 初期Running、成功Passed、catchでFailed |
| nativeStatus / managedStatus | 初期NotStarted、開始直前Running、成功Passed、該当phaseのcatchでFailed、未着手ManagedはSkipped |
| nativeExitCode / managedExitCode | nullable整数、Runから返ってから代入。未取得はnull |
| nativeStdoutPath / nativeStderrPath / managedStdoutPath / managedStderrPath | 各RunId配下の絶対パス |
| trxPath | 初期null、Managed開始前にartifacts/test-diag-p0/<Configuration>/<別GUID>/managed.trx |
| managedExecuted / managedPassed / managedFailed | 初期null、Get-ManagedTestVerdictの結果を代入 |
| failureReason / failureStage | 初期null、失敗時は分類接頭辞 + ': ' + 例外メッセージ / Setup,Build,Native,Managed |

まずrun.jsonを生成し、その後4ログ予約、型初期化、Build、Native、Managedへ進む。
同一ディレクトリの `run.<GUID>.tmp` にWriteAllText（BOMなしUTF-8、ConvertTo-Json -Depth 4）。
初回はMove、既存run.json更新はcaptureReady確認後にC#のReplaceRecordを呼ぶ。
成功したtmpは消え、失敗tmpは残り得る。明示Flush(true)はない。
catchは元の例外を保持し失敗記録を再試行する。再試行失敗はコンソールへ出し元例外をthrowする。
旧JSONが残る場合、メモリ内FailedとディスクのRunningが一致する保証はない。
初回作成失敗なら有効JSONがないこともある。Build/Setup失敗ではNativeはNotStartedのまま、ManagedはSkipped。
finallyはPop-Locationだけで、子停止や終了記録の保証ではない。
Test.ps1自身はexit文を持たずthrowで失敗を伝える。既存の別PowerShell -File呼出しでは失敗1／成功0。
ドットソース等の別呼び方の終了コードまで固定契約にしない。

## 6. 現状の異常系分類とP0/P1契約

| 現存分類 | 発生点・注意 |
|---|---|
| LogSetupFailure | runディレクトリ・初回JSON・ログ予約 |
| InitializationFailure | Add-Type初期化段階 |
| BuildFailure | Build実行 |
| LogWriteFailure | 工程記録更新、ログオープン/書込/排出例外など。現状は待機例外もこのreasonのままになる場合がある |
| InvocationFailure | Process.StartのStartError、Managedコマンド解決失敗 |
| NativeRunnerFailed | Nativeの取得済み非ゼロ終了 |
| RunnerFailed | Managedの非ゼロ終了。NativeRunnerFailedとは別名 |
| TrxMissing / ResultInvalid / ZeroExecuted / TestsFailed | P0の結果判定 |

根拠：Test.ps1:97-98,125-139,145-179、ManagedTestResult.ps1:1-114。
Get-ManagedTestVerdictはint RunnerExitCodeを要求するので、将来nullを渡して0に変換させてはいけない。
P0は今回のTRXの存在、DTD禁止、構造、数値、個別結果との件数整合、Completed、1件以上実行、失敗0を検査する。
最後にランナー非0をRunnerFailedとして優先する。終了0だけ／古いTRXだけでは成功にしない。
P1は `tests/JumpCommand.Tests/NativeTestRunner.h:30-39,48-94` のID一意性、START前flush、
PASS/FAILとsource、0件拒否を維持する。C++ std::exception/catch(...)を捕捉してFAIL継続する動作と、
OSレベルの未処理例外によるプロセスクラッシュは異なる。
`main.cpp:7-94`、NativeTestRunner.Tests.ps1:76-119のID・順序・38件契約は変更しない。

## 7. 障害モデル（現状の観測と設計案）

| 障害 | 観測できるもの | 現状の問題 / P2bの目標 |
|---|---|---|
| 正常0 | 実ExitCode、EOF、今回TRX | P0条件AND保存成功でPassedを維持 |
| 非ゼロ | 実ExitCode、部分/全ログ | 原因はunknown。Native/Managedの既存分類、後続停止 |
| 未処理例外 | 非ゼロや例外らしいstderr | コードだけでCrash確定しない。注入側証拠とrunner観測を分離 |
| 外部強制終了 | 終了を待てれば実ExitCode | 外部Killか自発終了かの自動確定はできない。runner自身のKillとは区別 |
| 無出力/部分出力ハング | 未終了、経過時間、ログ長 | 現状WaitForExit無期限。実行期限は出力量でリセットしない |
| 大量stdout/stderr後ハング | 2本の部分ログ | 並行排出と実行期限を両立 |
| 本体終了・パイプ残留 | 本体ExitCode取得、Pump未完了 | 現状WaitAll無期限。実行TimeoutとDrainTimeoutを分離 |
| 親PowerShell死亡 | 古いRunning、部分ログ | catch/finally不実行、子が残り得る。旧履歴を推定で書き換えない |
| Windows再起動 | 起動セッション相違、残留記録 | 終了時刻/原因/最終バイトを復元できない場合がある |
| 電源断 | 回復後に存在するファイル | OSキャッシュ・装置・FS次第。完全保存・JSON無破損を保証しない |
| ログ書込障害 | 例外、書込済みprefix | 保存できなかったバイトを再現したと主張しない。排出継続と非成功 |
| JSON更新障害 | 旧JSON、tmp、二次エラー | 旧有効記録の保持を優先。最終更新成功と処理完了を別に観測 |

## 8. 状態遷移案と成功条件

既存のoverall/工程状態集合は維持する。Timeout/Crashを新たなstatusにせずFailedと観測情報で示す。
成功には `exitObserved && exitCode==0 && stdoutEof && stderrEof && !logError`
と記録成功、Managedでは従来P0成功を要求する。終了コードがnullなら必ず非成功。

| 発生箇所 | Native / Managed / overall（最終記録に成功した場合） | 終了コードと分類案 |
|---|---|---|
| Native正常→Managed正常 | Passed / Passed / Passed | 0 / 0、failureReason=null |
| Native非0、クラッシュらしい終了、外部Kill | Failed / Skipped / Failed | 観測した実数 / null、NativeRunnerFailed |
| Native実行期限成立 | Failed / Skipped / Failed | 取得できれば実数、未取得null、ExecutionTimeout |
| Managed非0、クラッシュらしい終了、外部Kill | Passed / Failed / Failed | 0 / 実数、RunnerFailed（P0の判定優先を維持） |
| Managed実行期限成立 | Passed / Failed / Failed | 0 / 実数かnull、ExecutionTimeout |
| いずれか終了0だが排出期限超過 | 該当工程Failed、後続未開始ならSkipped / Failed | 取得済み0を保持、DrainTimeout。成功にしない |
| 待機API例外、終了コード取得不能 | 該当工程Failed / Failed | 未取得null、ProcessObservationFailure |
| 保存障害 | 該当工程Failed / Failed | 取得済みコードは保持、LogWriteFailure、補助エラーも保持 |
| 親死亡 | 最後に保存できた状態のまま | finishedAtUtcやコードを捏造しない |
| 最終JSON更新失敗 | ディスクは以前のRunning/Passed等のままもある | メモリの失敗・コンソール・残存tmpを補助証拠にする |
| 旧Runningを次回発見 | 旧JSON無変更、新RunIdを作る | 診断結果を新しい別記録へ。旧実行の成功/失敗を自動確定しない |

finishedAtUtcは親が今回の処理を最終化した時刻の意味を維持する。子の終了確認時刻は追加情報。
Killしたことと終了したこと、EOFと読取打切り、JSON保存要求と保存成功を分ける。

## 9. failureReasonとスキーマの提案

**推奨：schemaVersion=1を維持して既存項目の意味を変えず、診断情報を追加する。**
現状に読取専用の厳格スキーマ消費者は調査対象内では見つからず、既存テストも項目単位で読む。
ただし外部消費者が追加項目を許容するかは未確認。非許容が見つかれば新規runだけv2へ上げ、v1読取を残す。
旧JSONの書換え・一括移行は行わない。E0では実際のschemaを変えない。

failureReasonの `分類: 詳細` 形式と既存分類は保つ。Aでは新しいCrash/ExternalKill分類を追加しない。
BでExecutionTimeout / DrainTimeout / ProcessObservationFailure / CaptureWorkerFailure / OwnershipSetupFailureを追加する案。
停止要求失敗・終了未確認はprimary reasonを消さず、下記terminationの結果で表す。
record更新失敗は保存不能なrun.json自身に「保存成功」と記録しない。コンソールと別証拠で報告する。

追加項目案（全て未実装、旧v1欠落時はunknown/nullとして読む）：

| 場所 | 提案プロパティと意味 |
|---|---|
| owner | parentPid、parentStartTimeUtc、sessionId、bootId（取れなければnull）、作業ルート識別 |
| nativeObservation / managedObservation | pid、startTimeUtc、executablePath、exitObserved、exitObservedAtUtc、waitOutcome、timeoutMs、elapsedMs、timeoutEstablished |
| 同.termination | requested、requestSucceeded（API戻り値）、win32Error、exitConfirmed、treeExitConfirmed、confirmationDeadlineExceeded |
| 同.capture | stdoutEof、stderrEof、drainCompleted、drainTimedOut、bytesWritten各ストリーム、errors配列 |
| 同.worker | workerPid/startTime、所有Job方式、workerExitCode、最後に保存できた通知番号 |

プロセスのハンドル値は永続化しない。ハンドルは生存する監視者のメモリ内だけで保持する。
追加のネストに対応してJSON Depthも将来見直す。現在のDepth 4を無条件に流用しない。
`finalRecordWriteSucceeded` をrun.json内にtrueで先書きする案は採らない。
更新成否は呼出元の戻り・表示・テスト観測で検証する。複数障害では最初の根本イベントをprimary、
ログ/停止/記録の副次障害を順序付き補助情報とする。既存通常ケースの分類優先は変えない。

## 10. タイムアウト方式比較

| 方式 | 単純さ・両PS互換 | 排出・終了確認・子孫 | 親停止・テスト・P2a影響 |
|---|---|---|---|
| A：WaitForExit(Int32) | 最小、両方利用可。Stopwatchで残時間を管理 | Pumpを並行継続できる。本体の待機だけではパイプ/子孫に期限なし | 親死亡に無力。Aだけで待機上限完成とはしない。小さく単体検証可 |
| B：Task/イベント監視 | WaitAll(Task[],int)は共通。WaitForExitAsyncは5.1不可 | Task期限は同期Read/Writeを中止しない。Task放置後using Disposeとの競合 | タイマだけ足すと見かけ上の対策。既存C#変更範囲は中程度 |
| C：独立Watchdog | 別プロセス・所有関係が必要 | 親/workerの詰まりから独立。PID列挙だけなら取り違えとraceあり | 親死亡も監視できるが、不要な常駐サービスは過大 |
| D：期限付き監視者＋工程ごとの隔離capture worker＋Windows Job | Aより実装量増、共通Win32 P/Invokeで両PS対応可能 | Jobで今回worker/子孫のみ所有、workerを停止すればPumpのRead停止にも対応可能 | 親死亡は最後のJobハンドルcloseで停止を要求できる。Bの専用小工程として採否・互換性を検証 |

**推奨：待機はAの共通APIを使い、Bの完成形はD。** 単なるTask.WhenAnyやCancellationTokenでは
同期I/Oが停止するとはいえず、「期限内に呼出元へ戻る」を成立させるには実行境界が必要。
既存の小さなC#取得コードをworkerへ置く限定変更とし、汎用フレームワークやサービスにしない。
Dの実装量・起動オーバーヘッドは外部設計レビューの重点。Aの子非0記録は先行できる。
APIの存在は確認済みだがJob起動・パイプ残留対応の実装成立はE0では未実証であり、Bのゲートで実証する。

## 11. 安全なプロセス終了方式（Bの設計案）

1. 工程ごとに新しい非継承Jobハンドルを監視者Test.ps1側で作り、KILL_ON_JOB_CLOSEを設定する。
2. 現在実行中の同じPowerShell実体の絶対パスでcapture workerをCreateProcessWのCREATE_SUSPENDED /
   CREATE_NO_WINDOWで作る。Windows 11ではSTARTUPINFOEXのPROC_THREAD_ATTRIBUTE_JOB_LISTと
   EXTENDED_STARTUPINFO_PRESENTを使い、生成とJob所属を同じ生成要求に含める案を推奨する。
   lpApplicationNameを明示、引数引用・Unicode環境・cwdを固定する。
3. Job付き生成成功後にResumeThreadする。workerが子を作る前に所属を確定する。
   Jobを子へ継承させず、breakawayを許可しない。親や既存プロセスをJobへ追加しない。
4. workerは限定された工程だけを起動し、現状同様に2ストリームを排出する。
   Test.ps1内の専用worker entryをエンコードして同じシェルへ渡す案とし、外部パッケージを増やさない。
   P0の「Test.ps1とManagedTestResult.ps1だけをコピー」で成立する構成を維持する。
   公開テスト用CLIを製品へ増設せず、workerモードは内部の検証済みpayloadに限定する。
5. workerは開始/本体終了/排出完了をRunId・stage・連番付きの小さな状態ファイルに原子的置換で通知する。
   本体終了コードをPump待機より先に通知する。監視者だけがrun.jsonを書く。両者で競合更新しない。
   通知は実行ディレクトリ内の新規ファイルだけ。欠落/破損ならunknown、0へ補完しない。
6. 実行期限は子Start成功の通知からStopwatchで計る。worker起動の期限は別にする。
   無出力でも大量出力でも同じ実行期限。期限到達時に終了観測を再確認し、未終了ならtimeout成立を記録。
   直後に自然終了したraceは時刻・観測結果を残す。自然非0を後からTimeoutと改名しない。
7. timeout時は所有済み子のハンドルに終了要求し、workerは排出を継続する。猶予後も残れば
   TerminateJobObjectで所有Job全体の停止を要求する。Job終了要求に渡すコードと実観測コードは別物。
8. 本体終了は保持ハンドルの期限付き待機、子孫はJobのactive process accounting等で期限付き確認。
   Kill()/TerminateJobObjectの成功だけでexitConfirmed/treeExitConfirmed=trueにしない。
9. パイプ残留は本体終了後のDrain期限で打ち切る。まず所有子孫を停止してEOF回収の機会を与え、
   workerまで残る場合はJob全体を停止、最終の終了確認を期限付きで行う。排出不完了を明示する。
10. Job付き生成等の失敗ではworkerをresumeせず、作成済みなら得たハンドルの対象だけを停止・待機する。
    PID再検索・全dotnet列挙・taskkill /IM・無関係プロセスへfallbackしない。
    停止不能・確認期限超過は非成功で所有識別情報を表示し、後続工程を実行しない。

親強制終了時、Jobの最後の非継承ハンドルが閉じれば所属プロセスの停止が要求される。
親死亡と子停止の間に瞬時性を保証しない。ハンドル漏れ、外側Jobの制限、特殊な生成経路は検証対象。
外部サービスが代理生成したプロセスはこの所有範囲に含めない。既存Launcher・IPC・Explorerへ停止要求しない。
Nested Job制約により割当不能なら安全に失敗し、PIDツリー列挙で代替しない。
比較案の「suspended生成→AssignProcessToJobObject→resume」だけでは、生成と割当の間に親が死亡すると
未所属のsuspended workerが残り得る。子本体は未開始でもworker回収の穴になるため、完全な親死亡対応とはしない。
JOB_LISTによる生成をB1で両PSから実証し、生成前後・resume前後の親死亡も検査する。
JOB_LIST利用不能時は非所属起動へfallbackせず非成功とする。これは.NET 10専用APIではなくWin32の機能である。
OS/ドライバーが停止している場合や監視者自身のJSON I/Oが永久停止する場合まで、壁時計の絶対上限を保証しない。
それはプロセス/ストレージ障害モデルの限界として残す。

## 12. 期限値、部分ログ回収、呼出元の上限

推奨CLI案：NativeTimeoutSeconds / ManagedTimeoutSeconds（0は無効）、
TerminationGraceSeconds、DrainTimeoutSeconds。負値・overflow・変換失敗を実行前に拒否する。
実行期限と停止猶予と排出期限は独立させ、JSONへ実効値を保存する。
既定実行期限は当初0。実684件を根拠なしに打ち切る変更を入れない。
明示値の暫定運用候補はNative120秒／Managed600秒。ただし採用済み既定値ではなく、
前工程のビルドなし全体最大約98秒に余裕を付けた暫定候補であり、負荷時保証はない。
実装前に保存済みTRXの時刻を補助利用し、将来Debug/Releaseの工程別・冷間/温間・負荷ありの
複数測定から最大値と余裕を提示する。E0で実テストを追加実行しない。

初期候補：worker準備30秒、終了猶予5秒、排出10秒、最終worker/Job確認5秒。
これらも実測確定値ではなく模擬試験と性能評価で承認する値。大量ログの遅い保存では10秒が不足し得る。
通常worker終了待機をもう一度無期限に呼ばない。APIはInt32ミリ秒の有限sliceとStopwatchで管理する。
工程上限は概念上 `準備 + 実行期限 + 終了猶予 + 排出 + 最終確認`。
実行期限無効なら工程全体の有限上限はないと明記する。Buildにも別途上限はない。
正常本体終了でも排出に期限を設定する運用は、Bの互換性レビューと負荷測定を通してから採用する。

部分ログは元のbyte prefixを保存し、終了理由や打切り表示をログ本文へ混入させない。
子がFlushしてパイプへ出したことと、workerがファイルへ書いてFlushしたことは別のcheckpointで検証する。
テストは既知markerがログに見えた後にKillして、そのprefixを最低期待値にする。
Kill直前の未回収bytes、子内の未Flushデータ、半端なUTF-8末尾は欠け得る。
取得済み子ExitCodeを通知していても、その通知自体が保存不能なら親ではnullが正しい。
同期Readを別TaskからDisposeするだけで必ず解除できるとは仮定しない。
CancelSynchronousIoは専用スレッドと競合・完了確認が必要なので最初の方式にしない。
worker停止後はそのプロセス内Taskも消え、監視者の出力FileStreamと競合しない。

## 13. 古いRunning記録の診断

Runningは「最終の有効記録が未完了」を示す。Crash確定・孤児確定・失敗確定ではない。
開始時刻の古さだけでtimeoutや死亡と判定しない。旧run.jsonとログは読取専用。
新RunIdごとに新規ディレクトリを作り、診断結果も新しい場所に別記録として保存する。

| 証拠 | 解釈案 |
|---|---|
| 親PID＋作成日時＋session＋実行パス一致、現在実行が確認できる | StillRunning候補。別セッションを止めない |
| 親同一identityが不存在、子同一identityは生存 | ParentGoneChildPresent。停止許可とは別。自動Killしない |
| 親子とも同一identity不存在 | NoMatchingProcesses。終了記録欠落の原因はunknown |
| boot識別が信頼できて相違 | PreviousBoot。再起動前の実行。電源断か正常再起動かは不明 |
| アクセス拒否、ID欠落、v1にPIDなし、時刻不整合 | Unknown。PIDだけで補完しない |
| 他証拠では完了、JSONのみRunning | RecordFinalizationUnconfirmed候補。旧JSONをPassedへ変更しない |

boot情報は取得方法・権限・精度の検証後に使い、得られなければnull。
PID再利用は開始時刻等との照合で排除する。ただしこの照合は診断であり、後刻のKill権限には使わない。
ライブ停止には作成時から保持したProcess/Jobハンドルだけを使う。
多数の履歴はstream列挙で処理し、LastWriteTimeの最大や固定履歴件数でRunIdを決めない。
検証は実行前後の集合差と旧ファイルmanifestで行う。自動修復・自動削除は行わない。

## 14. ログとrun.jsonの耐久性

現状Flush()は各Write後にFileStreamのバッファを排出するが、Flush(true)と同じ物理同期ではない。
子内バッファ→pipe→Pumpバッファ→FileStream→OS cache→装置という段階を区別する。
プロセス死亡では既にOSへ渡ったprefixは通常読めるが、電源断後に同じprefixが残る保証は別。
flushToDisk=trueもストレージ/コントローラーが要求を正しく履行する前提があり、絶対保証ではない。

| 同期方針 | 利点 | 負荷・限界 | 推奨 |
|---|---|---|---|
| 現状各chunk Flush() | プロセス異常終了時のユーザー空間buffer損失を抑える | OS cacheまで。回数に応じたI/O負荷 | A/Bでは維持 |
| 各chunk Flush(true) | OS中間bufferへの同期要求を強める | 8192 bytesごとの強制同期は大量出力・SSD・遅延に不利 | 不採用 |
| 一定間隔/byte量でFlush(true) | 電源断時の損失windowを縮める方向 | 周期中の損失、追加同期と競合設計、測定必要 | Dの明示opt-in候補 |
| 正常/捕捉可能異常終了時Flush(true) | 同期回数を抑え、完了ログの耐久性を改善 | 親/worker強制終了時に呼べない、I/Oが止まる場合あり | Dでログ終端に採用を推奨 |

run.jsonは同一ローカルNTFSボリューム内のtmp→置換を前提（今回C:はNTFSと確認）。
提案は、tmpをFileStreamで作りUTF-8 JSONを全量書込、Flush(true)が成功してから閉じ、
C#のFile.Replaceで更新する。初回Moveも同一volume。置換後の再open/Flush(true)は必要性と費用をDで比較する。
File.Replaceによる通常観測上の置換と、ディレクトリエントリを含めた物理永続化を同一視しない。
ReplaceFileWのWRITE_THROUGH flagはサポートされないため、File.Replaceだけで電源断安全とはいえない。
共有違反の既存試験は旧JSON保持を確認しているが、あらゆるFS/装置障害での無破損を証明しない。
置換APIの部分失敗・破損JSON・孤立tmpを診断で扱い、旧有効記録を先に削除するfallbackを禁止する。
tmp書込失敗、同期失敗、置換失敗、失敗記録の再更新失敗を別に注入する。
ログとJSONは複数ファイルであり、同時トランザクションではない。JSONが最新でもログ末尾が失われ得る。
復旧時にtmpを無条件に最新記録へ昇格しない。破損ファイルは保全し診断エラーにする。

容量管理は別工程。自動削除を足すと今回の旧履歴保護と競合し、保持要件・容量閾値・利用者の選択が必要。
P2bでは容量上限を保証せず、書込エラーの検出と非成功、RunId別のサイズ観測を優先する。
模擬大量出力は生成量を制限し、本物のディスク満杯・ACL変更・電源断を起こさない。

## 15. 隔離障害注入テスト計画（全て設計案・E0未実行）

基礎：TestRunLogging.Tests.ps1:1-109の新規WorkDirectory/実Pump probe、111-170の模擬EXE、
171-209のmirrorと呼出元保存、210-329の既存正常/保存障害/履歴検査を参照した。
既存All81チェックを改変せず、新規 `tests/Script.Tests/TestRunFailure.Tests.ps1` 案へ分離する。
P0 ManagedTestResult.Tests.ps1は24判定/13プロセス、P1はPS7専用ArgumentList使用であり、
新規ハーネスへそのまま5.1非対応APIをコピーしない。

### 共通事前状態・証拠・終了条件

全行はPS5.1/7、Debug/Releaseで実行可能にする計画。Native/Managedに適用するG02-G12/G16/G19/G20は
役割を入替えて各々実行し、Managed注入時はNativeを正常に完了させる。
例外：G13はNative実行中とManaged実行中の両方、G18は構成対を直接比較する。
別シェル・別case・再試行ごとに新規外部WorkDirectoryとRunIdを使う。
mock PATHを先頭固定、Build stubは実build禁止、通常設定へのoverrideは隔離先だけ。
実SDK、Launcher、実IPC/Shell、既存セッションのプロセスを注入対象にしない。

専用模擬EXEは.NET Framework cscの共通C#構文で将来作成。親PID/作成日時/実パス/RunId nonceを
制御側へ通知してから動作開始する。出力markerの発行と保存側観測を別々に記録する。
未処理例外でWindows Error Reporting等の遅延が起き得るため、模擬プロセス内のエラーモードを
将来検討し、OS全体のWER設定は変更しない。G03も外側の期限を設ける。

記号：S＝正常（Passed/Passed/Passed、0/0、今回TRX成功）。
F＝注入工程Failed、overall Failed、Native注入ならManaged Skipped/null。
R＝最後に保存済みのRunning（旧ファイルを修復しない）。
K＝外部制御側が専用模擬プロセスへ指定する停止コード（例137）、runnerは独立に実観測を照合。
未取得はnullでありKを推定代入しない。U＝未処理例外由来の実コードを外側で観測、固定値を移植契約にしない。

時間は模擬用：実行期限T=2秒、終了猶予G=2秒、排出D=2秒、最終確認C=2秒、worker準備W=10秒。
外側制御の1ケース上限H=30秒（両工程正常の起動を含む）。遅い環境での調整は明示記録し、無制限再試行しない。
T/G/D/C/Wを製品既定へ流用しない。異常ケースでH到達なら試験FAIL、所有Jobだけ停止し確認する。
OS停止を除きH内に片付かなければ残存所有情報を保存して停止し、次ケースへ進まない。

全行の証拠E：caller.stdout/stderr/exit、工程raw logs、run.json、残存tmp、通知連番、PID作成時刻/実パス、
注入イベントUTC/Stopwatch、実観測終了コード、TRX有無、開始前後manifestとSHA256/サイズ、cleanup成否。
外側ハーネスは期待失敗を確認できれば終了0、Test.ps1の非0とは区別する。
共通cleanup Q：外側制御が開始時から保持する専用Job/handleだけを停止・期限付き確認、ロック/streamを閉じる。
証拠は削除せず次回別パス。finallyだけに頼らず、外側制御が親を失った場合もJob closeで回収する構造。

| ID | 事前状態・模擬動作 | 注入タイミング | 子の実終了コード期待 | run.json / Test.ps1 -File終了期待 | ログ期待 | 待機上限 / 証拠 / 後片付け |
|---|---|---|---|---|---|---|
| G01 | 新mirror、両方短い出力、Managed有効TRX | 注入なし | 各0 | S / 0 | 既知全文完全一致、空stderrも区別 | H / E / Q |
| G02 | 対象が既知stdout/stderr後return 7（Native）/9（Managed） | 自発終了 | 7/9 | F、既存NativeRunnerFailed/RunnerFailed / 1 | 全文、終了コード保持、Crash断定なし | H / E / Q |
| G03 | markerをFlushし未処理例外throw | 保存marker確認後release barrier | 非0のU | F、既存runner分類 / 1 | marker prefix、stderrは実際出た分。例外本文の完全一致不要 | H、WER遅延も検出 / E＋注入証明 / Q |
| G04 | stdout marker後待機 | ファイルでmarker確認後、所有対象外部停止 | Kを実観測 | F、既存runner分類、timeout=false / 1 | stdout prefix、空stderrを成功と混同しない | H / E＋Kill戻り / Q |
| G05 | stderr marker後待機 | stderr保存確認後停止 | Kを実観測 | G04同様 / 1 | stderr prefix、stdoutと分離 | H / E / Q |
| G06 | 両方marker後待機 | 両保存確認後停止 | Kを実観測 | G04同様 / 1 | 両prefix、相互混入なし | H / E / Q |
| G07 | 無出力で待機 | T到達 | 停止後実数またはnull（未確認ならcleanup FAIL） | F、ExecutionTimeout、成立/要求/確認を別記録 / 1 | 予約空ログ、EOFと未出力の区別 | W+T+G+D+C、外側H / E / Q |
| G08 | 部分出力後待機 | T到達 | G07同様 | F、ExecutionTimeout / 1 | 保存marker prefix、後続Passedなし | 同上 / E / Q |
| G09 | 両出力各1MiBを出してから待機 | T到達 | G07同様 | F、ExecutionTimeout / 1 | 受取済みprefix、両方進行、保存byte数整合 | 同上 / E＋stream量 / Q |
| G10 | 本体0、子孫が継承write handle保持し待機 | 本体終了通知後D到達 | 本体0を保持、子孫停止コード別 | F、DrainTimeout、executionTimeout=false / 1 | 本体prefix、排出不完了を検出。本体0で成功にしない | W+正常本体+D+G+C、外側H / E＋子孫所有 / Q |
| G11 | ハング、停止要求前後で自然終了するbarrier派生 | T境界、Kill失敗/終了直前も派生 | 観測実数/null | F又は期限前正常S、raceの観測順で判定 / 1又は0 | 取得分、要求成功と終了確認を別assert | H / E＋全観測時刻 / Q |
| G12 | 既知byte列後ハング | 保存checkpoint後T到達 | G07同様 | F、ExecutionTimeout / 1 | checkpoint以前byte完全一致、末尾消失は明記 | H / E＋期待prefix hash / Q |
| G13 | 制御→Test.ps1→worker→専用模擬の構造、対象待機 | Runningと保存prefix確認後、親Test.ps1だけ外部停止 | 親K、子はJob停止後実数か未観測 | R、finishedAt未補完 / 親の実K（1と仮定しない） | 保存prefix、旧run非更新 | H / E＋Job終了確認 / Q。親finally不要 |
| G14 | G13のRとhashを保持、既存mirrorの同rootで正常再実行 | 新RunId開始 | 新各0、旧は再取得しない | 旧R不変、新S / 新0 | 旧hash/サイズ不変、新4ログ別パス | 各H / E＋集合差 / Q |
| G15 | 更新前有効JSONを保全。tmp書込/Flush/置換/二次更新に障害 | barrierで各更新境界、専用lock又はStream probe | 起動前ならnull、起動後は実観測のみ | F記録又は旧R等、記録更新失敗を表示 / 1 | 既存ログprefix保持、旧JSON有効性とtmp診断 | H / E＋注入点/前後JSON / Qでlock解除 |
| G16 | 実PumpのWrite/Flushが一定byte後例外 | 専用Stream probe、別にworker保存障害派生 | probeは子なし、統合は実0/非0保持 | probe対象runなし、統合F LogWriteFailure / 統合1 | 書込prefix、以後排出継続、成功主張なし | probeもH、統合H / E＋Read量/Write回数 / Q |
| G17 | 失敗→成功→失敗の3実行、実行前集合保存 | 各回別RunId | 7→0→9等を役割ごと照合 | 各F/S/F / 1/0/1 | 先行全記録・ログhash不変、全履歴件数固定に依存しない | 各H / E＋全旧集合 / Q |
| G18 | Debug/Release各々失敗と成功 | 構成を交互指定 | 対応実数 | 構成別F/S / 1又は0 | run/TRX/4ログの構成・RunId非共有 | 各H / E＋パス照合 / Q |
| G19 | 日本語・空白を含むroot/exe/ログパスでG03/G06 | 各保存marker後 | U/K | F、該当既存分類 / 1 | UTF-8明示読取、path実在、raw byte保持 | 各H / E＋引数/実パス / Q |
| G20 | stdout/stderr双方を別書込ループ、出力量上限各8MiB後ハング | 出力中にT到達、disk error併発は別派生 | 観測実数/null | F、ExecutionTimeout＋補助保存障害 / 1 | 両prefix、期限判定が出力で延期されない | H / E＋量/停止時刻/cleanup / Q |

G10はProcess.Startの既定継承を推測せず、専用模擬内で必要なwrite handle継承を明示し、
本体終了後にもEOFが来ない事前条件そのものを証明する。外側Job以外のプロセスへpipeを渡さない。
G11にはAPI停止要求失敗・終了確認期限超過をテスト用境界で注入する派生を含め、実OSの権限や他プロセスを変更しない。
G14の追加派生で「今も生存」「親だけ死亡」「両方不存在」「前boot」「アクセス拒否」「PID再利用」を
観測providerの固定fixtureで検証する。生きている無関係PIDを実際にKillしない。
G15はFile.Replace前後の失敗を分け、既存の共有違反1件を電源断試験と呼ばない。
G16は既存の実Pump probe方式を拡張し、PowerShellのPSObjectをMethodInfo.Invokeへ直接渡さない。
E0では模擬EXE新規作成・実行・Kill・電源断を一切行わない。

## 16. PS5.1/7互換性とAPI根拠

E0で両シェルのリフレクションと現行Initialize-TestCaptureだけのAdd-Typeコンパイルを実施した。
Run/Pumpは呼ばず、テスト用EXEは作成・実行していない。api-ps51.json / api-ps7.jsonに保存。

| 項目 | Windows PowerShell 5.1.26100.9711 | PowerShell 7.6.6 | 採用案 |
|---|---|---|---|
| 実ランタイム | CLR 4.0.30319.42000、Framework Release 534296 | .NET 10.0.12 | SDKの対象.NETとホストランタイムを混同しない |
| Add-Type | 現行埋込C#がコンパイル成功 | 同左 | 共通の古いC#構文を使い、将来追加P/Invokeは各々コンパイル検証 |
| WaitForExit | ()、(Int32) | 加えて(TimeSpan) | Int32とStopwatch |
| Kill | ()のみ | ()、(Boolean) | 共通Kill又は所有Job。Kill(true)依存禁止 |
| WaitForExitAsync | なし | あり | 依存しない |
| Task.WaitAll | Task[]、Task[]+Int32等 | 同左＋新overload | 型を明示、期限だけではTask中止にならない |
| FileStream.Flush | ()、(Boolean) | 同左 | Flush(true)は両方利用可能、Dで費用検証 |
| File.Replace | 3/4引数void | 同左 | C#内nullを維持 |

Startの失敗はWin32Exception/InvalidOperationException等、WaitForExitは関連付け不正等で例外、
有限待機の戻りbool=falseは未終了。Killはvoidで非同期の停止要求であり、例外と終了確認を別に扱う。
Task待機はfaultならAggregateException等、FileStreamはIOException等、Replaceは共有/パス/権限の例外を考慮する。
PSのMethodInvocationException等のラッパーと元のInnerExceptionも証拠に残す。
例外の日本語/英語Message全文に分類を依存させない。すべてのOS障害の例外型が同一とは仮定しない。
P/InvokeはSetLastErrorと適切な戻り値を確認し、x64の構造体配置・SafeHandle・close責任を検証する。

一次資料（2026-10-16参照、API仕様の確認。実機故障試験の代替ではない）：

- [Process.WaitForExit](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.process.waitforexit)：有限待機と終了観測。
- [Process.Kill](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.process.kill)：停止要求後の待機、子孫終了確認の限界。
- [FileStream.Flush](https://learn.microsoft.com/en-us/dotnet/api/system.io.filestream.flush)：通常flushと中間buffer同期の違い。
- [File.Replace](https://learn.microsoft.com/en-us/dotnet/api/system.io.file.replace)：置換の契約と例外。
- [Job Objects](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects)：所属・継承と最後のhandle close。
- [AssignProcessToJobObject](https://learn.microsoft.com/en-us/windows/win32/api/jobapi2/nf-jobapi2-assignprocesstojobobject)：割当とnested job制約。
- [UpdateProcThreadAttribute](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute)：Windows 10以降のJOB_LISTによる生成時所属。
- [Process creation flags](https://learn.microsoft.com/en-us/windows/win32/procthread/process-creation-flags)：suspended/no-window/breakaway。
- [TerminateJobObject](https://learn.microsoft.com/en-us/windows/win32/api/jobapi2/nf-jobapi2-terminatejobobject)：所属プロセスに限定した停止要求。
- [CancelSynchronousIo](https://learn.microsoft.com/en-us/windows/win32/api/ioapiset/nf-ioapiset-cancelsynchronousio)：取消要求と完了は別。
- [ReplaceFileW](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-replacefilew)：置換失敗とWRITE_THROUGH非対応。

## 17. 設計判断12項目

各行は現状と提案を分離した判断表。詳細テストは上記G番号を参照する。

| # | 現状 / 選択肢 | 推奨と理由 | リスク・互換性・検証 |
|---|---|---|---|
| 1 既定timeout | 現状無期限 / 有効か無効 | 当初無効。測定前の684件誤停止を避ける | ハングは明示設定なしで残る。G07-G09、測定後に既定変更を別承認 |
| 2 工程別時間 | 制限なし / 共通か別 | Native/Managedを別設定、負荷構成が違う | CLI増。両PSで引数検証、G07を両役割 |
| 3 CLI | Configuration/NoBuildのみ / envかCLI | CLI明示を優先し実効値を記録、0無効 | 範囲/overflow/単位検査、既存呼出し互換 |
| 4 Kill後確認 | 現状Killなし / 要求だけか有限確認 | 同一handle待機＋Job所属数確認 | 要求成功でも未終了あり。G11失敗派生 |
| 5 ツリー | 現状管理なし / PID列挙、Kill(true)、Job | JOB_LISTによる生成時所属とsuspendで所有関係を固定 | P/Invoke増、外側Job制約。両PS/G10/G13、生成途中の親死亡、失敗時安全停止 |
| 6 Pipe | 現状WaitAll無期限 / Task取消かworker | 排出期限＋所有worker境界、部分prefix保持 | 強制打切りで未回収損失。G10/G12/G20 |
| 7 Timeout分類 | 現状未検出 / 非0推測か観測 | 期限成立の独立bool、ExecutionTimeoutとDrainTimeout | 境界race。G11時系列、既存非0分類維持 |
| 8 Running | 現状残留し得る / 書換えか別診断 | 旧記録不変、identity/boot付き読取診断 | 古いv1はunknown。G13/G14の派生 |
| 9 schema | v1固定 / v1加算かv2 | v1に追加、既存意味維持。外部厳格consumerがあれば新runのみv2 | 外部consumer未確認。旧v1 fixture、新項目欠落、Depthの検証 |
| 10 Flush(true) | 各chunk Flush() / 毎chunk、周期、終端 | A/B現状維持、DでJSON tmpとログ終端に強同期 | 性能と保存停止、物理保証限界。G15/G16＋別性能比較 |
| 11 容量管理 | 現状無制限 / P2b内か別 | 別工程。保存障害対策と旧履歴保護を先行 | 容量増は残る。G09/G20は生成量制限 |
| 12 最初の実装 | 現状非0処理あり / timeoutからかAから | P2b-A、取得済みcodeの保持と異常終了観測を先に固定 | Aだけではhang解消しない。G01-G06、既存P2a/P0/P1回帰 |

## 18. P2b工程分割とレビューゲート

各工程で開始HEAD/dirty状態を再確認し、D1・設定・全旧証拠・既存差分をmanifest比較する。
許可された将来工程でだけTest.ps1等を変更する。E0は変更しない。
各工程の未commit差分を新しい専用reviewファイルへ出し、次工程へ自動進行しない。
正式全回帰とcommitは外部レビュー後の別ゲート。P0/P1/P2aコードの変更を前提にしない。

| 工程 | 限定変更候補 | 受入条件と模擬検証 | 互換性・停止ゲート |
|---|---|---|---|
| P2b-A 異常終了観測 | scripts/Test.ps1、新規TestRunFailure.Tests.ps1、docs/test-diag-p2b-a.md | G01-G06/G19。非0をCrashと断定しない、取得済みExitCodeを例外でも保持、部分ログ、既存分類、記録最終化。実外部Killは専用模擬のみ | P2a各81/P0各84/P1 PS7 64を適切な隔離で確認。ハング対策を混入させない。外部レビューで停止 |
| P2b-B1 所有境界 | 同Test.ps1、新規テスト、B設計記録 | JOB_LIST付きsuspended worker生成→resume、通知、生成/割当失敗、生成途中を含む親死亡で回収、無関係sentinel不変。新しいworker生成/Jobは専用模擬だけで実証 | P0の2ファイルcopy互換、両PS Add-Type、既存非0/正常系。成立しない場合B2へ進まない |
| P2b-B2 timeout/排出 | 上記限定ファイル | G07-G12/G20、両役割、独立期限、Job停止要求と終了確認、排出不完了、race/停止失敗、有限cleanup | CLI既定無効を維持。正常排出期限の既定採用は測定ゲート。P2a/P0/P1互換、外部レビューで停止 |
| P2b-C 中断診断 | Test.ps1内の小さな読取診断又は限定helper（採用時copy契約も見直す）、新規テスト、C文書 | G13/G14/G17/G18、PID再利用/boot/権限不明、旧JSON非変更、多履歴集合差 | v1読取互換、無関係生存run不停止、全旧hash不変。外部レビューで停止 |
| P2b-D 書込耐久性 | Test.ps1、新規テスト、D文書 | G15/G16、Flush失敗/置換障害/二次障害、G09/G20性能比較。電源断保証を主張しない | P2a/P0/P1正常系、byte完全性、同期回数・所要時間測定、物理装置障害は未証明と明記 |

AのG04-G06外側制御自体にも専用Jobと上限が必要。実Test.ps1の所有境界を先取り変更せず、
新規テストの外側制御に閉じ込める。B1の本体worker生成は実テスト本体で試さない。
G17/G18の履歴保護はA/Bでも毎回併せて検査する。Cまで保護検査を先送りしない。

## 19. 未決事項と推奨する次工程

次は **設計の外部レビュー**。レビュー後の最初の実装候補はP2b-A。
未実装のB1/B2/C/D、M3-D1-R1、M3-D2へこの工程から進まない。

ユーザー／外部レビューで判断する事項：

1. 当初実行timeoutは既定無効、明示指定候補120/600秒とする運用方針。代替は測定を先行し有効既定を決定。
2. Bで所有capture worker＋Jobまで導入して排出待機を切れる範囲を確保するか。
   代替の小さなWaitForExit追加だけならパイプ/同期I/Oの上限と親死亡回収は未達として工程を縮小する必要がある。
3. 終了猶予/排出/worker準備の候補値の実測確定と、正常時の排出期限を既定有効にする時期。
4. v1追加項目を許容しない外部consumerの有無。なければ加算互換、あれば新規のみv2。
5. Dの終端強同期を既定にするか、明示opt-inにするか。性能測定後に決定。周期強同期は初回には追加しない。

これらはE0の設計提案を外部評価する論点であり、今ユーザーの返答を待って実装へ進むための質問ではない。
追加仕様の決定は次工程の明示指示へ含める。

## 20. E0自己レビューと未実装の範囲

- 現コードの型・引数・reason・全JSON項目と行番号を確認。推定APIを現存仕様として書いていない。
- P0のTRX AND条件、P1のID/START flush、Debug/Release、未取得null、非0と原因の区別を維持。
- 無期限待機箇所、source.Disposeの例外、Run未return時のExitCode喪失、二次記録障害を明示した。
- Job/workerは共通Win32による設計案、E0実証なし。親死亡・OS/ディスク停止時の限界を明示した。
- ログ排出打切りとEOFを分離し、Task期限だけでRead解除を保証していない。
- PID単独停止、既存dotnet/Launcher/Explorer/IPC停止、旧Running書換えを提案しない。
- File.Replaceと物理永続化を区別し、模擬注入を電源断耐久性の証明と呼ばない。
- 新規スキーマ、タイムアウト、Kill、模擬EXE、ログ強同期、回復処理、容量管理は全て未実装。
- E0のコード検証は読取と両PSでの現行Add-Type/API確認だけ。製品テスト・全回帰・Shell復元は再実行していない。
- レビュー差分は本設計書1ファイルだけ。インデックスを触らず、新規隔離HEADへの適用と逆適用・空白チェックを行う。
- 最終保全結果と差分サイズ/SHA256は今回の外部完了報告に記録する。外部レビュー未了のため正式設計承認とはしない。
