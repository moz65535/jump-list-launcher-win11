# TEST-DIAG-P0：C# 0件実行の誤成功防止

2026-10-15 JST。判定：**TEST-DIAG-P0 PASS candidate**。

## 変更と範囲

`scripts/Test.ps1`のC#実行へTRX取得と結果検査を追加した。判定は
`scripts/ManagedTestResult.ps1`、副作用を隔離した検証は
`tests/Script.Tests/ManagedTestResult.Tests.ps1`に置く。新規外部パッケージなし。
製品コード、Buildスクリプト、Native実行ファイル、D1の5ファイルは変更しない。

既存のDebug/Release引数、`-NoBuild`、Native→C#の順序、Native非0時のthrow、
C#の対象プロジェクトと`--no-build --no-restore --nologo`を維持する。
既存スクリプトにはフィルター機能がなく、今回は追加しない。
現在のC#実行単位はLauncher.Testsの1回だけである。

## 成功のAND条件

ランナー終了コード0 AND 今回のTRXが存在 AND XML構造・カウンター・個別結果が整合
AND executed > 0 AND failed = 0 AND 異常状態なし AND ResultSummaryがCompleted。

`total`は発見・結果総数、`executed`は実行件数として分ける。
実行件数を648に固定せず、1件、7件など任意の正常件数を許可する。
全スキップは拒否し、一部スキップを含む正常実行は許可する。

TRXは`artifacts/test-diag-p0/<Debug|Release>/<GUID>/managed.trx`へ保存する。
各実行専用の新規GUIDディレクトリを使い、既存ファイルを検索・流用しない。
フォルダー作成に失敗した場合も成功扱いしない。これはP0の結果取得に必要な
最小限の保存であり、stdout/stderrの包括保存・再試行管理は追加していない。

XMLはTRXの2010名前空間を指定して読む。TestRun、ResultSummary、Counters、
Resultsの必須構造を確認し、欠落・重複を拒否する。DTD・外部エンティティを禁止する。
必須カウンターはtotal/executed/passed/failedに加えerror/timeout/aborted/
inconclusive/passedButRunAborted/notRunnable/notExecuted/disconnected/inProgress/pending。
カウンター属性は非負のInt64範囲の整数に限定する。

個別UnitTestResultの数・outcomeを集計し、Countersと照合する。
成功時はexecuted=passed+failed、total=executed+notExecuted、個別結果との件数一致を要求する。
未完了・中断等の状態を成功にしない。今後ランナーの結果形式が変わった場合も、
形式を確認するまで失敗扱いとなる。

## 終了コードと出力

`dotnet test`の直後に`$LASTEXITCODE`をローカル変数へ保存する。
TRXが正常でも非0終了ならRunnerFailed。TRX検査によってランナー失敗を上書きしない。
外部コマンドの呼び出し・出力先作成のPowerShell例外はInvocationFailureとして区別する。
検査失敗はthrowを伝播し、既存の例外契約を維持する。
`powershell.exe/pwsh -File`の最終終了コードは模擬プロセスで0／非0を確認した。
外側の呼び出し元が例外をcatchして握りつぶす動作を防ぐものではない。

成功時は構成、実行単位、executed/passed/failed、runnerExitCode、TRXパスとPASSを出す。
失敗理由はZeroExecuted、TrxMissing、ResultInvalid、TestsFailed、RunnerFailed、
InvocationFailureに分ける。ResultInvalidはXML破損、必須情報欠落、不正カウンター、
結果との矛盾や未完了状態を含み、具体的な詳細も表示する。
実行件数を確定できない場合はexecuted=unknownとし、0と捏造しない。
ランナー非0と結果側異常が重なる場合はRunnerFailedを主分類にし、結果側の理由も残す。

## 副作用を隔離した検証

テストは毎回新しいリポジトリ外WorkDirectoryを要求する。
Test.ps1と判定ヘルパーを隔離先へコピーし、Nativeとdotnetを偽のEXEに置換する。
偽EXEはWindowsに既存の.NET Framework C# compilerで生成し、模擬TRXのコピーと
指定した終了コードの返却だけを行う。実dotnet、製品EXE、実WPF・IPC・Shellは呼ばない。
Build.ps1も隔離先ではthrowするスタブとし、検証時は必ず-NoBuildを使う。
子プロセスに限って偽dotnetのPATHを優先し、通常環境のPATHは変更しない。

| 検証 | PowerShell 7.6.6 | Windows PowerShell 5.1.26100.9444 |
|---|---:|---:|
| 判定正常ケース | 3 PASS | 3 PASS |
| 判定異常ケース | 21 PASS | 21 PASS |
| プロセス境界正常ケース | 3 PASS | 3 PASS |
| プロセス境界異常ケース | 10 PASS | 10 PASS |
| 補助条件を含むチェック総数 | 84 PASS | 84 PASS |

異常系は0件、全スキップ、ランナー非0＋正常TRX、未生成、空、破損、Counters欠落、
executed欠落・非数値、failed非数値、負数、Int64範囲超過、カウンター矛盾、
正のtotalで実行0、通常失敗、Aborted summary/counter、部分結果、名前空間違い、
Counters重複、DTDを含む。別名の過去TRXが今回の欠落を補わないこと、
2実行単位をそれぞれ判定したとき一方の0件を他方のPASSで隠さないことも確認した。
現在のTest.ps1に複数実行を追加したわけではなく、将来も単位ごとにこの検査が必要である。

プロセス境界では終了コード、Native先行、Native失敗後のC#未実行、0件・欠落の理由と
unknown表示、Debug/Releaseの分離、毎回異なる結果パス、正常時PASS表示を確認した。
スクリプト3ファイルの構文解析は成功。ScriptAnalyzerは未導入で、追加インストールしない。

既存の全回帰Debug/Release各648件TRX、D1 Debug/Release各54件TRXの計4ファイルを
読み取り専用で新ヘルパーに通し、すべてPASSと判定した。これはランナー再実行ではない。
全C#・C++回帰、ビルド、実Launcher、IPC、UAC、JumpList登録、Explorer、設定・レジストリ
操作は実施していない。

検証の再実行例（WorkDirectoryは未使用の絶対パスへ置き換える）：

```powershell
pwsh -NoProfile -File tests/Script.Tests/ManagedTestResult.Tests.ps1 -WorkDirectory C:\isolated\new-p0-run
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/Script.Tests/ManagedTestResult.Tests.ps1 -WorkDirectory C:\isolated\new-p0-run-51
```

## 保護・レビュー・次工程

開始時master、HEAD `98b16f5bd794f5b84a7e867b995343732f8a414f`。
開始時の既存変更はD1の5ファイルだけで、サイズ・SHA256・Git状態をリポジトリ外に記録した。
既存review.diffも存在・サイズ・SHA256を記録した。
終了時にD1の5ファイルと既存review.diffのサイズ・SHA256、HEAD、branch、通常Git
インデックスの不変を確認した。Git状態の増分はP0の4ファイルだけである。
`git diff --check`はPASS。P0専用差分は通常インデックスを使わず、P0の4ファイルだけで
生成した。逆適用の`--check`もPASS。既存review.diffは上書き・再生成していない。

残存P1：C++のケース名・開始記録不足、クラッシュ・ハング時の識別。
残存P2：stdout/stderr標準保存、包括的な試行履歴管理。
今回これらを修正しない。全回帰、外部レビュー、commit/push、D1-R1、D2は別工程とし、
PASS candidateの提出後に停止する。
