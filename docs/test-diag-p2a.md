# TEST-DIAG-P2a：ログ保存・実行履歴（未完了）

2026-10-16 JST。**TEST-DIAG-P2a BLOCKED**。commit/push未実施。
master、HEAD `d3912ad0e734bcb3c77ef6a4953ae5e75a2bd2cd`。

## 実装案と現在の差分

Test.ps1内に小さな.NET Process APIベースの取得処理を追加した。
既存P0の隔離テストはTest.ps1とManagedTestResult.ps1だけをコピーするため、
別ファイルへの依存を追加していない。外部パッケージなし。
ManagedTestResult.ps1とNativeの製品・テストコードは変更していない。

1呼び出しごとにGUID RunIdを発行し、次を新規作成する構成。

```text
artifacts/test-runs/<Debug|Release>/<RunId>/
  run.json
  native.stdout.log
  native.stderr.log
  managed.stdout.log
  managed.stderr.log
```

既存ディレクトリを再利用しない。各ログをCreateNewで予約し、工程の実行状態と終了コードを
区別して記録する。未取得の終了コード・件数はnull。日時はUTC ISO 8601文字列を生成し、
製品側でJSONを読み戻してDateTimeへ変換する処理は追加していない。
開始記録は実行前に作り、一時ファイルとFile.Replace/Moveで更新する設計。
**ただし下記の置換障害があり、正常に動く実装としては未検証・未完成である。**

stdout/stderrは別の.NET Taskでバイト列を読み、別FileStreamへ書き出す設計。
同一ストリーム内の順序を維持し、各チャンクでFlushする。書込失敗後も読み取りを継続し、
子プロセスのパイプ詰まりを避けた上で保存エラーを返す意図である。終了コードは別項目へ保持。
その挙動・日英UTF-8・大量出力の検証は、今回の停止地点では未到達。

状態遷移は全体Running、工程NotStartedからRunning、Passed/Failedを予定する。
Native失敗時はManagedをSkippedとし、例外を再送出する。
Managedの引数とP0のTRX検査は維持し、TRXは従来の
artifacts/test-diag-p0/<Configuration>/<GUID>/managed.trxへ新規生成してrun.jsonから参照する。
保存障害はLogSetupFailure/LogWriteFailure、起動障害はInvocationFailure、Native非0は
NativeRunnerFailedとする。P0のRunnerFailed/TrxMissing/ResultInvalid/ZeroExecuted等は変更しない。

## 初回模擬検証と停止理由

tests/Script.Tests/TestRunLogging.Tests.ps1を新規追加した。模擬Native/dotnetを
.NET Framework csc.exeでコンパイルし、リポジトリ外の別WorkDirectoryで実行する構成。
PowerShell 5.1で日本語リテラルを正しく読むため検証スクリプトはUTF-8 BOM付き。

PowerShell 5.1と7の両方で、最初のNative終了7のケースが失敗した。
実際にはNative起動直前のrun.json更新で次の呼出しが失敗していた。

```powershell
[IO.File]::Replace($temporary, $recordPath, $null)
```

5.1はパス形式エラー、7は `The path is empty. (Parameter 'path')` を報告した。
PowerShellからの第3引数nullの受け渡しが空パスとして扱われる問題が原因と判断した。
失敗記録更新も同じ箇所で失敗し、元のエラーと二次記録エラーの両方をコンソールに表示した。
子PowerShellの実終了コードは両方1。Native/Managedの模擬EXEはまだ起動されておらず、
nativeExitCodeはnull。開始時の有効JSON（overallStatus=Running、両工程NotStarted）と
4つの空ログが残る。終了7を期待する検査で明確にFAILとなり、誤ってPASSにはしていない。

指示書の「模擬テスト失敗」で停止する条件に従い、コードの修正・反復再実行は行っていない。
次工程への最小修正案は、C#側の小さな置換関数で実際の.NET nullを渡す方式等を検討し、
両バージョンで置換と障害処理を先に検証すること。これは提案のみで未実装。

## 検証の到達範囲

- Test.ps1および追加検証スクリプトのPowerShell構文解析成功。
- PowerShell 7で埋め込みC#のコンパイル成功。
- 両バージョンで開始JSONと4ログの新規作成まで到達。Native起動前の置換で停止。
- 模擬スイート完走0。両バージョンとも最初の1ケースでFAIL。
- 初回の呼出元stdout/stderr、実終了コード、run.json、一時ファイル、空ログを保持。
- 失敗→成功の履歴保護、構成分離、日本語、大量出力、保存途中障害、起動障害、
  正常な終了コード保存・伝播、正常TRX対応付けは未検証。
- P0の84チェックとP1の64チェックは今回未実行。過去の結果を今回のPASSとして扱わない。
- 実C#684件・Native38件、フルビルド、実WPF・IPC・Shell登録・UACは実行していない。

## 変更・保全・提出

P2aの対象はscripts/Test.ps1、tests/Script.Tests/TestRunLogging.Tests.ps1、本記録の3ファイル。
M3-D1の5ファイルと既存review.diff、P1レビュー差分、P0のTRX判定と既存テスト、
Nativeランナーと38件の本体、通常設定3ファイルを開始時のSHA256・サイズ等と終了時に照合する。
HEADとGitインデックスは維持し、ステージ・commit/pushしない。
artifacts/test-runsは既存.gitignoreのartifacts/で除外されるため.gitignore変更なし。

未完成の3ファイルだけを含むreview-test-diag-p2a.diffを新規生成し、元のレビュー差分を
変更しない。サイズ・SHA256・対象一覧・逆適用チェックと保全結果はリポジトリ外の完了記録へ保存する。
今回の差分はBLOCKED状態の確認用であり、レビュー合格や実装完了を意味しない。

P2bのクラッシュ・ハング・強制終了・耐久性強化、ログ容量管理は未着手。
M3-D1-R1、M3-D2以降にも進まない。完了報告後に停止する。

## P2a-R1：File.Replace修正と再検証（2026-10-16 JST）

**TEST-DIAG-P2a-R1 BLOCKED**。既知の置換障害は修正したが、PowerShell 5.1の
模擬テスト側で別のUTF-8読み込み障害を検出したため停止した。以下は前回記録の追記である。

### 修正内容と初期化順序

TestRunCaptureV1へ小さなReplaceRecord(sourcePath, destinationPath)を追加し、
C#内部でFile.Replace(sourcePath, destinationPath, null)を呼ぶ。
PowerShellからFile.Replaceへ直接$nullを渡す経路を除いた。

初回run.jsonは従来のFile.Moveで作る。次に4ログを予約し、Initialize-TestCaptureが
成功したらcaptureReadyをtrueにする。Native開始記録の更新より前にC#ヘルパーが利用可能となる。
既存run.jsonを更新するときは初期化済みを確認してからC#側の置換関数を呼ぶ。
初期化失敗時にはInvocationへ進まず、元のエラーを報告する。失敗記録の更新時もこのガードを通し、
未初期化の型を呼ばず有効な開始記録を保持する。初期化失敗自体のプロセステストは今回未到達。

一時ファイルはrun.jsonと同じディレクトリ内のGUID付きパス。
正常な更新で一時ファイルが消え、ロックによる失敗では元の有効JSONが変化しないことを確認した。
失敗した更新の一時ファイルは削除せず診断証拠として残す。

模擬テストのRunId特定は、呼び出し前のrun.jsonパス集合と呼び出し後の集合の差に変更した。
新規記録が1件であることを呼出元・模擬EXEの双方で確認し、LastWriteTimeUtcの順序へ依存しない。
保存先作成失敗ケースだけは0件を期待する。RunIdの本番生成は従来のGUIDのまま。
呼出元の診断パイプは模擬専用ラッパーでUTF-8を明示し、製品スクリプトへテスト用引数は追加していない。
既存検証にScope=NativeFailureを追加し、最初のケースだけを全体スイートと分離して検証できるようにした。
失敗証拠比較にはSHA256に加えてサイズの一致も追加した。

### 実測結果

| 検証 | PowerShell 5.1.26100.9711 | PowerShell 7.6.6 |
|---|---|---|
| run.json初期化・置換単独検証 | 10チェックPASS、スクリプト終了0 | 10チェックPASS、スクリプト終了0 |
| Native終了7の再検証スイート | ログパス照合でFAIL、スクリプト終了1 | 7チェックPASS、スクリプト終了0 |
| 模擬Nativeの実終了コード | 7 | 7 |
| Test.ps1を呼ぶ子PowerShell実終了コード | 1 | 1 |
| 記録上のoverall/native/managed | Failed / Failed / Skipped | Failed / Failed / Skipped |
| managedExitCode | null | null |

置換単独検証はリポジトリ外の新規WorkDirectoryで実施。初回作成、連続2回の更新、JSON有効性、
新しい内容への変更、別記録不変、正常時の一時ファイル消滅、存在しない置換先での失敗、
ロックされた置換先での失敗と有効JSON保護、未初期化ガードを確認した。
ロックによる異常は隔離ファイルだけで発生させ、ACLや通常設定は変更していない。

Native終了7のケースは両方で模擬EXEが実際に起動し、Managed模擬EXEは未起動だった。
UTF-8を明示した読み取り調査では、両方の保存JSONにnativeExitCode=7、managedExitCode=null、
failureReason=NativeRunnerFailed、終了日時があり、Native stdoutにSTART/FAILと日本語、
stderrに別の日本語エラー情報が保存されていた。呼出元にもRunId・理由・正しいパスが出ていた。
この調査をもって、失敗した5.1検証スイートをPASSへ変更していない。

### 新しい停止原因

模擬テストのInvoke-Case内のGet-Content -Raw | ConvertFrom-Jsonに-Encoding UTF8の指定がない。
Test.ps1が生成するrun.jsonはBOMなしUTF-8なので、PowerShell 5.1では既定エンコーディングで
読み込まれ、日本語のディレクトリ名を含むnativeStdoutPath等が文字化けする。
そのためfailure-paths-and-reason-visibleが失敗した。

同じ保存済みファイルへの読み取り専用調査で、既定読み取りとUTF-8読み取りのパスは不一致、
既定読み取りのパスは表示ログに存在せずファイルとしても存在せず、UTF-8読み取りのパスは
表示ログに存在し、実在ファイルを参照することを確認した。
新しい原因の失敗を検出した場合の停止指示に従い、この読み込み箇所は修正・再実行していない。
次の最小修正候補は、模擬テスト内のBOMなしUTF-8 JSONを読む箇所に明示的なUTF-8読み取りを
揃えること。Get-Contentの文字コード指定はJSON文字列の復号であり、日時型変換の回避とは別問題である。

### 未実行・未確認と保全

P2a模擬スイート全体、P0の84チェック、P1の64チェックは今回未実行。
正常→Managed成功、Managed失敗分類、TRX対応付け、失敗→成功の履歴保護、大量同時出力、
空stderr、保存途中障害、起動障害などの全体検証には進んでいない。
Native終了7ケースにTRXがないのは、Managedを実行していないためである。
実Managed684件、実Native38件、フルビルド、実WPF・IPC・Shell登録・UACは実行していない。

変更対象は引き続きTest.ps1、TestRunLogging.Tests.ps1、本記録の3ファイルだけ。
旧review-test-diag-p2a.diffは35,765 bytes、SHA256
0B63C04F76814A4CF200524264BECBBDBF044884DF70C4F60B75FB1EB118A908を開始時に照合した。
前回BLOCKED証拠71ファイルを開始・終了時で照合し、削除・上書きしない。
新たな証拠とレビュー差分review-test-diag-p2a-r1.diffは別の場所・名前で保存する。
master・HEAD・インデックス、D1、既存レビュー差分、P0/P1、通常設定3ファイルの最終照合結果と
新差分のサイズ・SHA256・適用チェックはリポジトリ外の完了記録へ残す。

commit/push未実施。P2b、M3-D1-R1、M3-D2へ進まず、BLOCKED報告後に停止する。

## P2a-R2：UTF-8読み取りの明示と全模擬スイート再開（2026-10-16 JST）

**TEST-DIAG-P2a-R2 BLOCKED**。UTF-8読み取りの既知障害は解消した。
Allスコープの初回実行で別のManaged起動障害を検出したため、追加修正・再実行せず停止した。

### 変更範囲

TestRunLogging.Tests.ps1のGet-ContentによるJSON読み取り5箇所へ、-Encoding UTF8だけを追加した。

1. Invoke-Case内のrun.json読み取り。
2. Native/Managed両方に使用するrole-started.json読み取り。
3. Managed開始時のnativeStatus等を再確認するmanaged-started.json読み取り。
4. 障害注入用Build.ps1のhere-string内のrun.json読み取り。
5. 最終RunId一覧の収集時のrun.json読み取り。

既存のReadAllTextはUTF-8明示または.NET既定のUTF-8読み取りであり変更していない。
状態・件数・終了コードの判定を緩めず、ConvertFrom-Jsonの日時変換も変更していない。
Test.ps1はR1終了時からSHA256・サイズとも不変。
今回の増分ソース変更は上記テストスクリプトと本記録だけ。

### NativeFailure：両バージョンPASS

PowerShell 5.1.26100.9711と7.6.6で、各々新しいリポジトリ外WorkDirectoryを指定した。
両方とも7チェックPASS、検証スクリプトの実終了コード0。
模擬Nativeの実終了7に対し、隔離Test.ps1の呼出元PowerShellは終了1となった。
Native/overallはFailed、ManagedはSkipped、managedExitCodeはnull。
模擬Nativeは起動され、Managedは未起動。failureReasonはNativeRunnerFailed。
有効なrun.jsonが残り、日本語パス・コンソールの診断パス・実在するログの対応が取れた。
Native stdoutのSTART/FAIL・日本語と、別stderrの日本語エラー情報を照合した。
R1で失敗した5.1のfailure-paths-and-reason-visibleも今回は通過した。

### All：両バージョンとも2ケース目でFAIL

NativeFailure通過後、さらに別の新規WorkDirectoryでAllを初めて実行した。
各バージョンで最初のnative-failureは7チェック通過したが、次のnormal-after-failureで
期待したTest.ps1終了0に対して実終了1となり、normal-after-failure-process-exitで停止した。
各々2回の隔離Test.ps1呼出しまで到達し、All検証スクリプト自体の実終了コードは両方1。
全スイート完走0。後続ケースを省略してPASSへ変更していない。

normal-after-failureの保存結果は両方とも次のとおり。

| 項目 | 実測 |
|---|---|
| Native状態 / 実終了コード | Passed / 0 |
| Native stdout | 日本語、START、PASS、1 cases, 0 failures |
| Native stderr | 別ファイルの日本語エラー情報 |
| Managed状態 / 終了コード | Failed / null |
| Managed実行 | 未起動、managed-started.jsonなし |
| Managed stdout / stderr | 予約済みの各0 bytes |
| 全体状態 | Failed |
| 失敗工程 / 分類 | Managed / InvocationFailure |
| Test.ps1呼出元終了コード | 1 |
| TRX | 専用パスは記録済み、ファイル未生成 |
| managedExecuted / Passed / Failed | すべてnull |

最初のNative失敗実行と次の実行は別のRunId・別ディレクトリへ記録された。
ただし2回目が成功していないため、失敗→成功の履歴保持検証は未到達。
初回失敗ログのSHA256・サイズ照合を行うスイート内チェックも、2回目の終了コード検査で
停止したため未実行であり、今回のPASS実績とはしない。

### 新しい障害の原因と次工程案

Test.ps1の次の既存P2a実装が、複数のApplicationInfoを返す。

```powershell
$dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop).Source
```

隔離環境のPATHには模擬dotnet.exeを先頭へ追加しているが、実SDKのdotnet.exeも存在する。
Get-Commandが両方を返し、そのSource配列がRunメソッドのstring引数へ渡される際に空白区切りで
連結される。このため「模擬exeのパス 実SDKのexeのパス」という存在しないファイル名で
Process.Startが失敗する。7の初回エラーに結合パスそのものが記録された。

両シェルで読み取り専用のコマンド解決調査を行い、候補が2件、先頭候補は模擬exeとして実在、
文字列化した結合パスは非実在であることを確認した。この調査ではexeを起動していない。
実SDKのdotnet test、実Managedテストは起動されていない。

次工程TEST-DIAG-P2a-R3の最小修正候補は、Test.ps1でGet-Commandの先頭候補だけを選択し、
同名Applicationが複数存在する状態でもPATH先頭の模擬exeだけを起動することを検証すること。
今回はTest.ps1を変更せず、Allの修正再実行も行っていない。

### 未到達・保全・提出

Managed成功・TRX整合性、Managed非0、TRX欠落/破損/0件、空stderr、Release分離、
大量同時出力、保存障害・起動障害の専用ケース、書込失敗後の排出、全RunId一覧の検証は未到達。
今回のInvocationFailureがFailed・nullとして保存され、元の起動理由とログパスが保持されたことは
初回証拠で確認したが、全異常系スイートのPASSを意味しない。二次記録障害ケースも未到達。

P0の84チェック・P1の64チェックはゲート未通過のため今回未実行。
実Managed684件・Native38件の全回帰、フルビルド、実WPF・IPC・Shell登録・UACは実行していない。
過去のPASSを今回の成功証拠として流用していない。

開始時にR1レビュー差分45,000 bytesとSHA256
9B558BBCABF7F9F2FEA33EFD4B5202836D787EBF49D2F54178ABA1BC7B49DFB5を照合した。
過去BLOCKED証拠は194ファイルを開始時に記録し、終了時に存在・SHA256・サイズを比較する。
D1、既存review.diff、P1/P2a/P2a-R1レビュー差分、P0/P1コード、通常設定3ファイルも保護する。
新しいreview-test-diag-p2a-r2.diffにはP2a全体の3ファイルだけを含め、
既存差分を上書きせず、サイズ・SHA256・適用/空白チェック結果をリポジトリ外へ保存する。

master・HEAD・インデックス維持、commit/push未実施。
P2bのクラッシュ・ハング・強制終了時の診断とログ耐久性は未着手。
M3-D1-R1、M3-D2へも進まず、BLOCKED報告後に停止する。

## P2a-R3：dotnet単一選択とAll再開（2026-10-16 JST）

**TEST-DIAG-P2a-R3 BLOCKED**。既知のdotnet複数候補問題は解消した。
5.1のAllスイート末尾で別のテスト用リフレクション障害を検出したため停止した。

### 修正範囲

Test.ps1のdotnet解決箇所だけを変更した。Get-Command -CommandType Applicationの出力を
Select-Object -First 1で単一ApplicationInfoに絞り、Sourceの空白・ルート付きパス・
ファイル実在を確認してから単一stringとしてProcess APIへ渡す。
候補0件と不正な選択結果は、従来のInvocationFailure分類で例外になる。
dotnet testの引数、WorkingDirectory、P0のTRX検査、終了コード取得、ストリーム処理は変更なし。
R2終了時のTest.ps1と比較し、この解決ブロック以外に変更がないことを機械的に確認した。

模擬テストには、起動したEXE自身の絶対パスを証拠へ保存する1行と、
normal-after-failureでManagedの実EXEパスがPATH先頭の模擬dotnet.exeであることを確認する
1チェックだけを追加した。以前のチェック・失敗条件・UTF-8読み取りは維持している。

### dotnet解決単独検証

実際のTest.ps1から解決ブロックを抽出して、リポジトリ外の新規WorkDirectoryで検証した。
実SDKのdotnet testを含め、解決単独検証ではEXEを1つも起動していない。

| 環境 | 複数候補 | 単一候補 | 候補なし | 結果 |
|---|---:|---:|---:|---|
| PowerShell 5.1.26100.9711 | 3件→PATH先頭の模擬1件 | 1件→その模擬1件 | 0件→例外 | 9チェックPASS、終了0 |
| PowerShell 7.6.6 | 3件→PATH先頭の模擬1件 | 1件→その模擬1件 | 0件→例外 | 9チェックPASS、終了0 |

複数候補は模擬2件と実SDK1件。選択は各隔離先の「日本語 first candidate/dotnet.exe」。
日本語と空白を含む実在フルパスが単一stringで返り、別候補の連結がないことを確認した。
単一候補・0候補は検証プロセス内だけPATHを変更し、finallyで戻した。永続的なPATH変更なし。
候補一覧と選択絶対パスは両環境のresolution-summary.jsonへ保存する。

### NativeFailure回帰

両環境で別々の新規WorkDirectoryへ実行し、各7チェックPASS、検証スクリプト終了0。
Native模擬EXEは実終了7、Managed模擬EXEは未起動。
Native/overallはFailed、ManagedはSkipped、managedExitCode=null、呼出元PowerShell終了1。
START/FAIL・日本語stdoutと別stderr、日本語の実在ログパスを照合した。

### Managed正常起動と5.1 Allの到達結果

5.1のAllを新しい隔離先で1回実行した。R2で止まったnormal-after-failureは通過した。
Native終了0・Passed、Managed模擬EXE実起動・終了0・Passed、overallStatus=Passed。
模擬EXE自身が記録した実パスは、隔離先の履歴 repo with spaces/fake-bin/dotnet.exeと一致。
実SDKは起動していない。今回専用TRXはCompleted、total=executed=passed=3、
failed=notExecuted=0で、P0のGet-ManagedTestVerdictが成功した。

5.1 Allは15回の隔離Test.ps1呼出しの期待終了コード・状態検査を通過した。
保存済み開始証拠による実プロセス数はNative模擬10回、Managed模擬8回。
NativeFailureスコープは別途各環境Native模擬1回・Managed0回。
以下のケースは5.1 Allで通過済み。

- Native失敗7でManaged未実行、失敗→成功の履歴分離と初回5ファイルのSHA256・サイズ不変。
- 通常成功、Release成功、Native/Managedの日本語stdout/stderr分離、作業ディレクトリ保持。
- 各工程の開始Running記録、終了状態・実終了コード、UTC日時、専用TRXとの対応。
- Managed非0（RunnerFailed）、TRX欠落・破損・0件のP0分類。
- 空stderrと未実行工程の区別、両工程・両ストリーム各256KiB超の大量出力、プロセス完了。
- stdout/stderrを開けない保存障害、run.jsonロック時の旧JSON保護と二次記録エラー表示。
- Native/Managed起動失敗時のnull終了コード、ログディレクトリ作成失敗時の未起動。

### 新しい停止原因

全プロセスケース後、書込失敗を模擬するprivate Pumpの単独検査で次が失敗した。

```powershell
$errorText = $pump.Invoke($null, @($inputStream,$outputStream))
```

初回エラーは「Object of type 'System.Management.Automation.PSObject' cannot be converted
to type 'System.IO.Stream'」。MethodInfo.Invokeに渡した引数配列のPowerShellラッパーが
Stream引数へ変換されず、Pump本体を呼ぶ前に失敗した。
これはdotnet解決とは別のテスト呼出し互換性問題であり、今回は修正していない。
5.1 All検証スクリプトの実終了コードは1。完走しなかったため最終summary.jsonは未生成で、
全チェック総数も未記録。全スイートをPASSへ格上げしない。

次工程TEST-DIAG-P2a-R4の最小案は、テスト側のC#呼出し補助で実際のStreamを使ってPumpを
検査する等、PowerShellのPSObjectを直接リフレクションへ渡さない方式にすること。
製品側のストリーム取得処理を変更する理由は、このエラーだけでは示されていない。
今回の書込途中障害と排出完了の検査は未到達。最終の全RunId一覧チェックも未到達。

5.1で新しい不具合を検出した時点で、7のAllは未実行のまま停止した。
P0の既存84チェック、P1の既存64チェックもゲート未通過のため未実行。
実Native38件・Managed684件の全回帰、実WPF・IPC・Shell登録・UAC、フルビルドは行っていない。

### 証拠・保全・次工程

R2レビュー差分51,737 bytes、SHA256
8D40988B818195901F140C226EE5D5389A5C422AE473B7207DDB9667DDEFD0FAを開始時に照合。
開始時点で実在した旧BLOCKED証拠417ファイルをSHA256・サイズ・一覧で記録した。
初回のAll失敗ログ、15ケースの呼出元終了コード、工程ログ、run.json、TRXを新しい場所で保持する。

変更はP2aの3ファイルのみ。D1の5ファイル、既存レビュー差分、P0/P1ファイル、通常設定3ファイル、
master・HEAD・インデックスを最終照合し、新規review-test-diag-p2a-r3.diffを作る。
サイズ・SHA256、逆適用・隔離HEAD適用・新規ファイルを含む空白チェック、保全結果は
リポジトリ外の完了記録へ保存する。旧レビュー差分は上書きしない。

commit/push未実施。P2bのクラッシュ・ハング・強制終了と耐久性強化は未着手。
M3-D1-R1、M3-D2へ進まず、BLOCKED報告後に停止する。

## P2a-R4：Pump検証ヘルパー修正・全模擬スイート完走（2026-10-16 JST）

**TEST-DIAG-P2a-R4 PASS candidate**。正式確定・コミットではない。
過去のBLOCKED実績は変更せず、今回の新規証拠による結果を追記する。

### 変更とprivate Pumpの検証方式

変更はTestRunLogging.Tests.ps1と本記録だけ。Test.ps1のSHA256・サイズは開始時から不変。
テストにInvoke-PumpCheckとScope=PumpOnlyを追加し、All末尾からも同じ検証を呼ぶ。
NativeFailureと既存15プロセスケース、以前のAssert条件は維持した。

テスト専用C#型P2aPumpProbeR4が、AppDomain内のアセンブリから実際のTestRunCaptureV1を探す。
同名の異なる型が複数見つかれば失敗する。宣言元がその型で、引数がStream, Stream、
戻り値がstringであるprivate static Pumpを厳密に取得する。
100000 bytesのTracking入力とWriteでIOExceptionを投げる出力をC#内で生成し、
C#内のobject[]へ入れてMethodInfo.Invokeを実行する。Pumpの処理の複製・再実装はない。
PowerShellからStreamやPSObjectをInvokeへ渡す経路は廃止した。
結果はメソッド名、実呼出し、エラー文字列、読み取り量、書込試行回数を含む小さなオブジェクト。
予期しない例外は握りつぶさず、ToStringによる内部例外を含む証拠を保存して再送出する。

PumpOnlyはFake EXEコンパイル・実行へ進む前にreturnし、テストプロセスを起動しない。
Initialize-TestCaptureを実Test.ps1のASTから取得して実行するため、別のPumpへ置き換えていない。

### 今回の実測

| 検証 | PowerShell 5.1.26100.9711 | PowerShell 7.6.6 |
|---|---|---|
| PumpOnly | 7チェックPASS、終了0 | 7チェックPASS、終了0 |
| NativeFailure | 7チェックPASS、終了0 | 7チェックPASS、終了0 |
| All | 81チェックPASS、終了0 | 81チェックPASS、終了0 |
| Allの隔離Test.ps1プロセス数 | 15 | 15 |
| P0既存互換性 | 84チェックPASS、終了0 | 84チェックPASS、終了0 |

順序はPumpOnly両環境→NativeFailure両環境→5.1 All→7 All→P0両環境→7でP1。
各実行のWorkDirectoryは別々のリポジトリ外絶対パスで、以前の証拠は再利用していない。
今回は検証失敗や原因不明の反復再実行なし。

PumpOnlyとAllの両方で、実メソッド名TestRunCaptureV1.Pump、PumpInvoked=true、
ErrorText=IOException: simulated mid-stream disk failure、ReadBytes=100000、
WriteAttempts=1を確認した。書込失敗後も入力全体を排出し、エラーを返す。
R3のPSObject→Stream障害は両環境で解消し、最終summary.jsonも新規生成された。

### 正常系・異常系・履歴・ログ

Allは従来の15ケースをすべて実行。各環境の実開始証拠はNative模擬10回、Managed模擬8回。
NativeFailureスコープは別途各環境Native模擬1回・Managed0回。
正常時はNative→Managedの順で実終了0、両工程・全体Passed。
Managedの実EXEパスはPATH先頭の模擬dotnet.exeであり、実SDKは起動していない。
正常模擬TRXは今回の専用パスに生成され、Completed、executed=passed=3、failed=0。

Native実終了7ではNative/全体Failed、Managed Skipped、managedExitCode=null、
呼出元PowerShell終了1。期待失敗を検証する外側スクリプトは終了0であり両者を区別する。
Managed非0はRunnerFailed、TRX欠落・破損・0件は従来のP0分類で失敗する。
Native/Managed起動障害では未取得終了コードがnullのまま残る。
stdout/stderr保存障害、ログディレクトリ生成障害も非ゼロ終了し、実行前の障害では本体を呼ばない。
run.jsonロックでは元の有効JSON（Running）を保護し、元エラーと二次記録障害を両方報告する。

NativeとManagedのstdout/stderrは別ファイル。日本語UTF-8、空stderr、START/PASS順序を確認した。
大量出力は各ストリーム32ブロックを完了し、両環境ともデッドロックなし。
さらに保存済み4ストリームずつを期待全文と読み取り照合し、8ファイルすべて完全一致した。
各環境のバイト数はNative stdout=262312、stderr=262232、Managed stdout=262236、stderr=262233。
サイズ閾値だけでなく、先頭メッセージ・ブロック数・末尾までの内容一致を追加の読取記録へ保存した。

実行ごとのRunId、Debug/Release分離、失敗→成功後の初回5証拠ファイルのSHA256・サイズ不変を
確認した。主履歴の9件はNative失敗、正常再実行、Release正常、Managed非0、TRX欠落、
破損、0件、空stderr、大量出力の既存9ケースに対応する。最終一覧は9件・重複0。
Native/Managed開始前のRunning記録、正常Passed、失敗Failed/Skipped、未取得null、
UTC ISO日時、P0の新規TRXパス対応を検証した。古いTRXを成功証拠として流用していない。

### P0/P1互換性と実行境界

P0は各24判定ケース・13プロセスケース・84チェックPASS。
0件・全スキップ・不正TRX・カウンター不整合・ランナー非0・Native失敗時のManaged未実行と
終了コード伝播を既存コードのまま確認した。

P1はPowerShell 7で既存64チェックPASS、検証スクリプト終了0。
事前にmain.cppと呼び出し先、RunnerHarness.cpp、検証スクリプトを読み、引数解析・名前文字列生成・
フレーム・JSON検査と隔離ログだけで、通常設定・実IPC・Shell登録の経路がないことを確認した。
既存Debug/ReleaseテストEXEは各38件PASS、START/PASS/FAIL各38/38/0、ID・順序一致。
隔離ハーネス18回で重複ID・0件拒否・出力失敗・START flush等を確認した。
ビルドしたのは診断用の隔離ハーネスだけで、製品やソリューションのフルビルドはしていない。
P1スクリプトの5.1移植は行っていない。

実Managed684件、実WPF・IPC・Shell登録・UACは未実行。
正式な実全回帰は外部レビュー後の別工程であり、P1診断内の既存38件実行と区別する。

### 読み取り確認・保全・残存範囲

Test.ps1を読み取り、Native→Managed順序、Native失敗時の停止、dotnet単一選択、
並行する2つのTaskと別FileStream、実終了コード、P0 AND判定、開始記録、C#内置換、
GUIDごとの非上書き、保存障害の例外伝播、不明値nullを確認した。R4で拡大修正はしていない。
実電源断・プロセス強制終了・ディスク故障による耐久性は今回保証していない。

開始時R3レビュー差分59,417 bytes、SHA256
E4A6DF2A43A66E177E741DCFE11F775CFB3396CEE0A8D3B3F838579ED0A418BFを照合した。
過去証拠は今回開始時に実在した998ファイルを一覧・SHA256・サイズで記録し、終了時と比較する。
D1、既存レビュー差分、P0/P1、通常設定3ファイル、Test.ps1、HEADとインデックスも照合する。
新しいreview-test-diag-p2a-r4.diffにはP2a全体の3ファイルを含める。
サイズ・SHA256、逆適用・隔離HEAD適用・新規ファイルを含む空白チェック、最終保全結果は
リポジトリ外の完了記録へ残す。旧レビュー差分・旧失敗記録を上書きしない。

残存P2bはクラッシュ・ハング・強制終了時の部分ログ診断、途中状態の判定強化、
物理ディスク永続化・書込耐久性。ログの自動削除・ローテーションは追加していない。
外部コードレビュー・実全回帰・正式確定・コミットは次工程。commit/push未実施。
P2b、M3-D1-R1、M3-D2には進まず、PASS candidate報告後に停止する。
