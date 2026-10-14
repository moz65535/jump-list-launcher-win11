# M3-C3a-SMOKE-P1: LaunchProbeの昇格状態記録

判定: **PASS candidate**。2026-10-14実施。開始・終了HEADは `9a94a95f5f437a1aa99823f9d7d48f1c44ed9914`、ブランチmaster。実UACスモークは未実施。commit/pushは行わない。

## 出力契約

既存の `arguments`（文字列配列）、`directory`（文字列）、`flags`（整数）、`showWindow`（整数）を維持する。出力ディレクトリは先頭引数、記録対象の引数はそれ以降。`launch-{PID}.json.tmp` に書き込み、`File.Move` で `launch-{PID}.json` として公開する。正常な観測後の終了コード17、引数なしの終了コード2を変更しない。

追加するフィールド:

| フィールド | JSON型 | 意味 |
| --- | --- | --- |
| processId | 整数 | 実行中のProbe自身のPID |
| tokenElevationSucceeded | 真偽値 | TokenElevation取得成功 |
| isElevated | 真偽値 / null | 成功時は昇格状態、失敗時は未判定 |
| tokenElevationError | オブジェクト / null | 昇格取得失敗情報、成功時null |
| administratorEnabledSucceeded | 真偽値 | Administrators SIDの有効状態の取得成功 |
| isAdministratorEnabled | 真偽値 / null | 現在のプロセストークンで有効か、取得失敗時null |
| administratorEnabledError | オブジェクト / null | グループ取得失敗情報、成功時null |

エラーオブジェクトは `kind`（win32 / managed）、`operation`（APIと情報クラス）、`win32Error`（整数 / null）、`hResult`（整数 / null）、`exceptionType`（文字列 / null）。Win32ExceptionにはNativeErrorCodeを、管理例外にはHResultと型名を記録する。メッセージ・ユーザー名・資格情報・トークン内容全体は記録しない。

## トークン観測と資源所有

`GetCurrentProcess` → `OpenProcessToken(TOKEN_QUERY)` によって自身のプロセストークンだけを開く。`GetTokenInformation(TokenElevation)` のDWORDが非ゼロなら昇格として記録する。これはAdministratorsへの所属とは独立した判定である。[TOKEN_ELEVATION仕様](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-token_elevation)

同じトークンの `TokenGroups` からBuiltinAdministrators SIDを探し、SE_GROUP_ENABLEDが立ち、SE_GROUP_USE_FOR_DENY_ONLYが立たない場合に有効とする。SIDが存在しない場合は取得成功・false。単なるSIDの存在を昇格とは解釈しない。[TOKEN_GROUPSの属性仕様](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-token_groups)

各情報クラスの失敗は個別に記録する。一方が失敗してももう一方を取得し、失敗した値はnullとする。OpenProcessToken失敗では両方が未判定となる。失敗直後にGetLastPInvokeErrorを保存する。トークンはSafeAccessTokenHandleとusingでCloseHandleし、TokenGroupsの可変長バッファはfinallyでFreeHGlobalする。無効ハンドルの場合もDisposeする。返却バッファ長と構造体配置を検証する。

小さな内部補助クラスのopen / elevation / administrator取得境界をテストから差し替える。Launcher.Testsの既存LaunchProbe参照を通常のProjectReferenceにして、InternalsVisibleTo経由で検証する。製品の起動サービス・IPC・設定モデル・JumpList処理には変更を加えない。

## 変更ファイル

- tests/LaunchProbe/Program.cs
- tests/LaunchProbe/TokenObservation.cs（新規）
- tests/Launcher.Tests/Launcher.Tests.csproj
- tests/Launcher.Tests/LaunchProbeTests.cs（新規）
- docs/m3-c3a-smoke-p1.md（本記録）

## 検証結果

Managedソリューションを `dotnet build Launcher.Managed.sln -c Debug/Release /p:SkipNativeBuild=true` でビルドし、LaunchProbe・Launcher・Launcher.Testsは両構成とも成功、警告0・エラー0。C++および結合x64ビルド、全回帰は今回の対象外。

関連フィルターは `FullyQualifiedName~LaunchProbeTests|FullyQualifiedName~ItemLaunchServiceTests|FullyQualifiedName~ShortcutLaunchTests`。

| 構成 | 成功 | 失敗 | スキップ |
| --- | ---: | ---: | ---: |
| Debug | 96 | 0 | 0 |
| Release | 96 | 0 | 0 |

新規13件は昇格と管理者有効状態の独立性、open / elevation / groupsのWin32・管理例外、nullとfalseの区別、無効ハンドルと成功・失敗時の解放、実Windows APIとの照合、実ProbeのPID・既存フィールド・引数・cwd・終了・原子的公開を検証する。WindowsIdentity.AccessTokenの独立したTokenElevation取得とWindowsPrincipal.IsInRoleによる照合を行い、現在のユーザーが非管理者であるとは仮定しない。

既存EXE・ShortcutのProbe実行テスト、requestId重複抑制、表示状態・引数・cwd、公開後のrename/deleteハンドルを保持したJSON読込の共有違反再現テストも全件成功。新規実プロセス待機にはWaitForExitAsyncと8秒の期限を使用し、固定Sleepや例外を隠す再試行は追加しない。

通常起動で観測した例（Release、ユーザー名・パス等を除外）:

```json
{"processId":49432,"tokenElevationSucceeded":true,"isElevated":false,"administratorEnabledSucceeded":true,"isAdministratorEnabled":false}
```

DebugのPID41652でも同じ真偽値を観測した。成功時の両エラーフィールドはnull。これは今回の通常起動で観測したトークンの結果であり、実昇格起動の検証結果ではない。

ビルドログ・TRX・テストログは `artifacts/m3-c3a-smoke-p1/` に保存する。通常設定3ファイルは前工程の保全記録に対してSHA256・長さ・更新日時がすべて一致した。通常設定の編集、Launcher実登録、JumpList更新、実UAC表示、実管理者起動、ACL変更は行っていない。JumpList復元は不要（accepted/rejected件数は該当なし）。

## 次工程の実UACスモークに残る準備

同一ユーザーの昇格と別管理者アカウントの資格情報入力は分けて扱う。別アカウントの場合、現在のユーザー専用の一時ディレクトリには書き込めない可能性がある。実行主体がProbe EXE・DLL・runtime関連ファイルを読み取り実行でき、隔離出力ディレクトリで一時ファイル作成・書込・renameによる公開を行えることを事前に確認する。今回ACLを変更していない。必要な権限を確認できない場合はスモークを開始しない。

次工程で隔離設定とIPC経路を準備し、使用EXE・出力先・通常設定/JumpListへの影響を提示して、ユーザーの明示的な実行許可を得る。UAC承認・キャンセルはユーザー本人の操作に限る。観測コード自体はrunasや権限取得を要求しない。

実UAC承認・キャンセル、標準ユーザーの資格情報ダイアログ、実昇格トークン・引数・cwd・表示状態は未検証。長時間のハンドル/ネイティブ資源リーク計測も未実施。今回確認した資源管理は単発の成功/失敗経路とSafeHandleの解放確認に限る。

外部コードレビュー・全回帰・コミットは次ターン。実UACスモークや次工程には進まない。
