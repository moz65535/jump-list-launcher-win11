# TEST-DIAG-P1：Nativeケース一意識別・開始記録

2026-10-15（JST）。**TEST-DIAG-P1 PASS candidate**。commit/push未実施。
開始・終了ともmaster、HEAD `0de4a337993e78896fbf70ccf993714c41cb68e5`。

## 原因と変更

既存Nativeはフレームワークなしのmain.cpp内の逐次検査で、11件の引数ケースと27件の追加
検査を集計する。先頭11件の失敗はargcだけを出力するため同じargcの入力を区別できず、
フレームヘッダーの3件はinvalid frame header、不正JSONの9件はbad JSON rejectedという
ラベルを共有していた。原因はケース表の識別情報不足と表示側での入力識別の省略である。

旧check(bool condition, label)は引数評価後に呼ばれ、そこでSTARTを出しても評価中の
例外・クラッシュ・ハングには間に合わない。条件本体を遅延評価する小さなテスト専用
Runnerへ登録し、STARTを書いてflushしてから本体を呼ぶ方式に変更した。
既存の入力・期待値・拒否条件・catchによる期待例外判定・実行順序・38件を維持する。
JSONサンプルや名前生成等の純粋な準備処理も各本体内へ置き、評価開始前の識別を可能にした。
共有していた純粋なJSONサンプル解析は各該当ケース内で行う。ケースの統合・削除はない。

## 一意IDとソース対応

固定したコード上のSuite.Case名を採用した。実行順・連番からIDを作らず、同じ入力・意味に
同じIDを使う。ユーザー名、個人パス、通常設定、資格情報をIDへ含めない。
テーブル定義にはsource_locationを持たせ、loop行だけでなくケースの定義行を記録する。
ログのソースはmain.cpp等のbasenameと行番号だけで、ユーザー固有の絶対パスを出さない。

実行前に登録全体の重複・空/空白入りIDを検査する。衝突時にはIDと双方の定義位置を記録し、
本体は1件も実行せず非0終了する。実行順序は登録順で、並列化は追加しない。

最終コードの38個のID（元の実行順）：

```text
CommandLine.NoArgumentsHelp
CommandLine.LongHelp
CommandLine.ShortHelp
CommandLine.Version
CommandLine.UnknownOptionRejected
CommandLine.EmptyOptionRejected
CommandLine.VersionExtraArgumentRejected
CommandLine.Next
CommandLine.Previous
CommandLine.UppercaseNextRejected
CommandLine.PreviousExtraArgumentRejected
Guid.CanonicalAccepted
Guid.EmptyRejected
Guid.PathRejected
Guid.BracedRejected
IpcV2.PipeName
IpcV2.DistinctMutexNames
IpcV2.Frame64KiBRoundTrip
IpcV2.BigEndianLength
IpcV2.InvalidMagicRejected
IpcV2.InvalidVersionRejected
IpcV2.InvalidReservedByteRejected
IpcV2.OversizeRejected
Json.StringField
Json.ArrayElements
Json.UnicodeEscapes
Json.MalformedObjectRejected
Json.RootArrayRejected
Json.DuplicateKeyRejected
Json.EscapedDuplicateKeyRejected
Json.LeadingZeroRejected
Json.TrailingCommaRejected
Json.UnpairedSurrogateRejected
Json.InvalidUtf8Rejected
Json.ExcessiveArrayDepthRejected
Json.Depth16Accepted
Json.Depth17EmptyContainerRejected
CommandLine.RunItem
```

## 出力と異常時

START/PASS/FAILを同じstdoutストリームへ出し、各レコード後にfflushする。
STARTの書き出し・flushに失敗した場合は本体を呼ばず失敗として停止する。
結果や最終集計の書き出し失敗も非0終了し、stderrに出力失敗を報告する。

```text
[START] Guid.PathRejected source=main.cpp:...
[PASS] Guid.PathRejected source=main.cpp:...
[FAIL] Harness.FalseAssertion assertion=false expected=true: mock condition must be true source=RunnerHarness.cpp:...
```

通常失敗はID、期待した条件、実測bool=false、ソース位置を記録する。
std::exceptionはID・実装由来の型名・what()、その他C++例外はID・unknown例外としてFAILにする。
捕捉できたケース失敗後は次ケースを実行し、失敗を集計する。型名は処理系依存である。
既存の期待した拒否を確かめるcatch(...)は本体側で維持し、意図した例外は成功条件の一部。

最終集計行は従来どおり`JumpCommand.Tests: 38 cases, 0 failures`。
全正常時0、失敗・捕捉例外・登録エラー・出力エラー時1を返す。
FailFast・アクセス違反等を捕捉する機能、ダンプ、タイムアウトは追加していない。

保存されたログにSTARTがあり同じIDのPASS/FAILがない場合、そのIDを未完了候補として
調査できる。逐次実行なので通常は最後のSTARTが該当する。ただし実クラッシュ・ハングは
今回再現していない。OS異常終了時の物理ディスク永続化、呼出元が出力を保存しない場合の
証拠保持、STARTより前の登録中停止、完了レコードの出力不能時の実際の本体完了までは
保証しない。未完了候補は原因確定ではなく、ハングと全体タイムアウトもこのログだけでは
区別できない。Nativeの非0終了は既存Test.ps1が拒否する。

自動進捗ファイル・包括ログ保存・ダンプ・強制終了は追加しない。P2へ分離する。

## 検証

Nativeの38件はCommandLine/Guid/フレーム/JSONの純粋な検査のみ。v2_namesは名前の
文字列生成であり、実IPC接続やShell登録をしないことを実コードで確認してから実行した。

既存Build-Native.ps1を-IncludeTestsでDebug/Releaseに実行し、Native helperとテストを
ビルドした。両構成終了コード0、警告・エラー出力0。プロジェクトのW4/警告エラー扱いを維持。
隔離ハーネスも既存Nativeプロジェクトから複製したC++20/v145設定でビルドし、両構成で
警告0・エラー0。元のvcxprojは変更せず、RunnerHarness.cppを本物の38件へ混ぜていない。

| 最終検証 | Debug | Release |
|---|---:|---:|
| Native実行 | 38 PASS | 38 PASS |
| START / PASS / FAIL | 38 / 38 / 0 | 38 / 38 / 0 |
| 一意ID / 一意定義位置 | 38 / 38 | 38 / 38 |
| Native終了コード | 0 | 0 |
| Native stderr | 0 bytes | 0 bytes |
| 隔離ハーネスモード | 8件成功 | 8件成功 |

NativeTestRunner.Tests.ps1の最終チェックは**54 PASS**。識別子と実行順はDebug/Releaseで
一致し、正常ログの未完了ケースは0。7モード/48チェックの初回検証後、定義位置と出力失敗
検証を追加したため最終コードを再ビルド・再検証した。失敗を繰り返してPASSにしたものではない。

ハーネスは通常成功、順序入替2通り、条件false、std例外、非std例外、重複登録、読み取り専用
streamへの出力失敗を検証した。失敗モードはすべて期待どおり終了1。
バッファを設定したstreamを本体内の別readerから読み、STARTが本体より前に書き出されて
いることを検証した。重複IDでは本体0件、衝突元の異なる定義行と終了1を確認した。
部分ログは実際の正常ログをメモリ内で最後のSTARTまで切り詰めて解析した模擬検証であり、
プロセスクラッシュ、無限ループ、FailFastは実行していない。

Test.ps1とP0の4ファイルはSHA256・サイズ不変。既存Test.ps1は終了コードを見るだけで、
失敗stderrの旧文言を解析していない。最終集計行も維持した。
通常ケースのFAILは今回stdoutへ統一するが、リポジトリ内に旧FAIL文言の解析処理は検出しなかった。
PowerShell 7で既存P0模擬検証（24判定＋13プロセスケース、84チェック）も全PASS。
Native失敗後にManagedへ進まないこととManaged TRX判定契約を維持した。
このP0検証も偽EXE・模擬TRXのみで、本物のC#684件は実行していない。

Native検証スクリプトの構文解析も成功。検証例（WorkDirectoryは未使用の隔離先）：

```powershell
.\scripts\Build-Native.ps1 -Configuration Debug -IncludeTests
.\scripts\Build-Native.ps1 -Configuration Release -IncludeTests
pwsh -NoProfile -File tests/Script.Tests/NativeTestRunner.Tests.ps1 -WorkDirectory C:\isolated\new-p1-run
```

## 変更ファイルと保護

- `tests/JumpCommand.Tests/main.cpp`
- `tests/JumpCommand.Tests/NativeTestRunner.h`
- `tests/JumpCommand.Tests/RunnerHarness.cpp`
- `tests/Script.Tests/NativeTestRunner.Tests.ps1`
- `docs/test-diag-p1.md`

Launcher/JumpCommand製品コード、Native vcxproj、Buildスクリプト、P0判定には変更なし。
通常設定3ファイルのSHA256・サイズ・更新日時を開始前と終了後で照合し、すべて不変。
Native実行経路にShell登録操作なし。実WPF/IPC、JumpList更新、実UAC、C#全回帰は未実施。

D1の5ファイルはSHA256・サイズ・存在・Git変更状態不変。既存review.diffもSHA256・サイズ
不変。Gitインデックス、ブランチ、HEADを維持し、P1以外の増分変更はない。
Git差分チェックと、P1の5ファイルだけの専用レビュー差分の逆適用チェックを行う。
通常インデックスは使わず、既存review.diffを再生成しない。
レビュー差分の最終サイズと保全結果はリポジトリ外の完了証拠に記録する。

残存P2：Test.ps1のstdout/stderr標準保存、包括的な実行履歴、初回失敗証拠保持。
外部レビュー・全回帰・コミットは次工程。P2、D1-R1、D2へ進まず提出後に停止する。

## TEST-DIAG-P1-R1：登録0件の誤成功防止

2026-10-15（JST）。**TEST-DIAG-P1-R1 PASS candidate**。外部レビューで、空のRunnerが
`JumpCommand.Tests: 0 cases, 0 failures`と終了0を返し得る問題が見つかった。

`Runner::run()`の先頭で`cases.empty()`を検査し、空なら既存のwrite/flush経路で
`[ERROR] Native test runner: no test cases registered`を出力して終了1を返す。
START/PASS/FAILと集計は出さず、本体を実行しない。エラー出力自体が失敗しても既存の
出力失敗検出が働き、戻り値は1。既存の失敗契約0/1、重複ID検査、通常38件の契約は維持した。

隔離ハーネスに`empty`モードを追加し、登録せずrun()を呼び、戻り値をプロセス終了コードへ
そのまま伝播する。PowerShell側で実終了コード1、0件エラー、START 0、PASS 0、成功集計なしを
両構成で検証した。各構成5チェック、計10チェック追加。既存54チェックの意味は変更していない。
ハーネス内で期待失敗を成功に変換しない。

| R1実測結果 | Debug | Release |
|---|---:|---:|
| Nativeビルド終了 / 警告 / エラー | 0 / 0 / 0 | 0 / 0 / 0 |
| ハーネスビルド終了 / 警告 / エラー | 0 / 0 / 0 | 0 / 0 / 0 |
| Native START / PASS / FAIL | 38 / 38 / 0 | 38 / 38 / 0 |
| 一意ID / 登録重複 | 38 / 0 | 38 / 0 |
| Native集計 / 終了 | 38 cases, 0 failures / 0 | 38 cases, 0 failures / 0 |
| 空Runner START / PASS / 終了 | 0 / 0 / 1 | 0 / 0 / 1 |
| ハーネス検証モード数 | 9 | 9 |

Native診断は**64チェックPASS、18ハーネス実行**、検証スクリプトの終了コード0。
通常成功、条件false、std/非std例外、登録重複、出力失敗、順序入替の既存モードも成功。
Debug/Releaseの38 IDと登録順は一致し、main.cppは開始時のSHA256・サイズと一致する。
テスト本体・入力・期待値・登録順は変更していない。実行前にmain.cppと呼び出し先を確認し、
純粋な引数解析・名前生成・フレーム・JSON検査だけであることを再確認した。

未使用の隔離WorkDirectoryでP0模擬テストも再実行し、24判定ケース・13プロセスケース・
**84チェックPASS、スクリプト終了0**。C#0件と不正TRXの拒否、Native失敗時のManaged未実行、
PowerShellへの終了コード伝播を確認した。P0の3ファイルは変更していない。C#684件は未実行。

R1の変更はNativeTestRunner.h、RunnerHarness.cpp、NativeTestRunner.Tests.ps1、本記録の4ファイル。
P1全体は従来のmain.cppを含む5ファイル。M3-D1、既存review.diff、HEAD、ブランチ、インデックスを
保護する。旧review-test-diag-p1.diffは開始時点で存在せず、SHA256・サイズ照合は対象外。
専用のreview-test-diag-p1-r1.diffをインデックスを変更せずP1全体から新規生成する。
差分サイズ・対象一覧・逆適用チェック・保全照合の結果はリポジトリ外の完了記録に残す。

診断分類A（正常38件）、B（ID付きFAIL）、C（登録重複）、D（登録0件）は両構成で確認済み。
Eは従来の保存ログ切り詰め検証を維持し、実クラッシュ・ハングを発生させていない。
残存P2は標準ログ保存、物理ディスク永続化、包括的な実行履歴、初回失敗証拠保持。
製品起動・実IPC・JumpList登録更新・実UAC・通常設定変更は行っていない。
外部レビュー・全回帰・コミットは次工程。commit/pushせず、P2、D1-R1、D2には着手しない。
