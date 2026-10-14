# M3-C2b: URI・.url 起動対応

開始日: 2026-10-14。開始時 HEAD:
`24be74a90d9eff9119cf7849255de9e8a9b997c9`、作業ツリー Clean。

## 起動方式と設定

`RunItem` は既存どおり GUID と requestId のみを受け取り、正規設定内の
有効な項目・グループを確認する。C++ ヘルパー、IPC、設定モデルは変更しない。

- `TargetType.Uri`: スキーム構文と絶対 URI の形式を検証し、制御文字・NUL・
  空白・サイズ超過を拒否する。`://` は必須にせず、スキームの許可リストや
  スキーム名による分岐は設けない。検証後の文字列を補正・変換しない。
- `TargetType.InternetShortcut`: 実在する絶対パスの `.url` ファイルに限定する。
  拡張子の大文字小文字は区別しない。内容の解析、関連付け先の解決、
  `.lnk` リーダーの呼び出しは行わない。不存在・ディレクトリは `TargetNotFound`。
- 両者とも `ProcessStartInfo.FileName` に元の URI／パスをそのまま設定し、
  `UseShellExecute=true` で Windows Shell に関連付け・起動先選択を委譲する。
  引数、作業ディレクトリ、Verb は空、WindowStyle は Normal。
- `Arguments=""`、`WorkingDirectory` 未指定または空、`WindowState=Normal`、
  `ShortcutMode=Reference`、`SourceShortcutPath` 未指定または空のみ対応する。
  その他の設定・未知の列挙値は `LaunchRejected`。アイコン等の表示用設定は
  既存の責務のままであり、Shell 起動引数にはしない。
- `RunAsAdministrator=true` は引き続き拒否し、`runas` は指定しない。
  OS／関連付け先が必要とする UAC は Windows に委譲する。
  schema v1 には設定の明示／省略の区別がないため、既定値は上書きなしとして扱う。

## 応答と回帰境界

Shell 呼び出しが例外なく戻れば `accepted`。戻り値が null でも成功扱いとし、
返されたプロセスがあればハンドルを破棄する。`accepted` は OS による受理を表し、
アプリの初期化・処理完了・終了コードは保証しない。

Win32 エラー 2/3 は `TargetNotFound`、5 は `AccessDenied`、1223 は
`UacCancelled`、その他（未関連付け 1155、740 を含む）は `LaunchFailed` とし、
status は `failed`。管理例外も既存の `AccessDenied`／`LaunchFailed` に変換する。
未登録スキームの事前判定・登録は行わず、OS の受理／失敗結果に従う。

既存の requestId キャッシュを維持する。処理中の重複は `Busy`、完了後は元の
応答を返し、失敗時も再起動しない。EXE と `.lnk` の処理・制約は維持する。
`.lnk` から URI／`.url` への起動拡張は今回行わない。

## 検証

以下の関連テストを Debug／Release で実施する（全回帰は次ターン）。

```powershell
dotnet test tests/Launcher.Tests/Launcher.Tests.csproj -c Debug --nologo /p:SkipNativeBuild=true --filter "FullyQualifiedName~ShellTargetLaunchTests|FullyQualifiedName~ItemLaunchServiceTests|FullyQualifiedName~ShortcutLaunchTests|FullyQualifiedName~RunItemSeparatesMissingDisabledAndUnsupportedTargets" --logger "trx;LogFileName=m3-c2b-debug.trx"
dotnet test tests/Launcher.Tests/Launcher.Tests.csproj -c Release --nologo /p:SkipNativeBuild=true --filter "FullyQualifiedName~ShellTargetLaunchTests|FullyQualifiedName~ItemLaunchServiceTests|FullyQualifiedName~ShortcutLaunchTests|FullyQualifiedName~RunItemSeparatesMissingDisabledAndUnsupportedTargets" --logger "trx;LogFileName=m3-c2b-release.trx"
```

- http/https、mailto、steam、ms-settings、未知の独自スキームの要求内容・原文保持。
- `.url` の絶対パス、不正な内容をアプリ側で解析しないこと。
- 不正 URI、制御文字、不存在・不正な `.url`、未対応設定・管理者指定の拒否。
- Shell 戻り値 null／非 null、Win32／管理例外の既存 IPC 応答への変換。
- 設定ファイルを保存・再読込し、GUID のみのパイプ要求を通じた成功／失敗の
  重複防止、および処理中の重複防止。
- IPC の任意 URI／target／commandLine 追加フィールド拒否。
- 既存 EXE／`.lnk` の LaunchProbe 実起動・引数・作業ディレクトリ・表示ヒント回帰。

旧テストの未対応ターゲットには引き続き未対応の Folder を使用する。
URI／InternetShortcut に EXE パスを与える拒否ケースを別テストに移し、
従来の拒否を維持した。初回 Debug はディレクトリ `.url` の期待コード不整合で
1 件失敗したが、ファイル不存在としての `TargetNotFound` に合わせて修正した。

最終結果: Debug 138/138、Release 138/138 成功、スキップ 0。
両構成の関連プロジェクトビルドも成功した。`git diff --check` 成功。
TRX は `tests/Launcher.Tests/TestResults/m3-c2b-debug.trx` と
`m3-c2b-release.trx`（Git 対象外）。

判定: **M3-C2b PASS candidate**。既存 `scripts/Export-ReviewDiff.ps1` で
`review.diff` を生成し、同スクリプトの disposable index で適用チェックする。
内容は読まず、生成成功時はサイズのみ報告する。

URI／`.url` の実 Shell 起動は未検証。ブラウザー・Steam・メール・Windows 設定、
未知スキームの OS UI／関連付け、既存アプリ再利用、UAC、関連付け先の処理完了は
確認していない。すべての新規 Shell 起動テストは注入した start デリゲートを使い、
ユーザーアプリやテストスキーム登録を使用しない。
Explorer 再起動、ピン留め、レジストリ変更は実施しない。

外部レビュー・全回帰・コミットは次ターン。commit/push は実施しない。
