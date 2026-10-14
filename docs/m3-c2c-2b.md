# M3-C2c-2b: 一般的なShell名前空間への対応

作業日: 2026-10-14（JST）。指示書の終端マーカー確認後に着手した。
開始時: master、HEAD `73ff47d2f28b7d1f7f88f57c9f052b926cbe0ee0`、Git Clean。

## 受付形式と設定

既存TargetType.ShellItemとTarget文字列を使用する。設定スキーマv1・保存形式・IPC契約は変更しない。
受け付けるのは以下の明示的な名前空間指定。

- shell:別名（接頭辞は大小文字を区別しない）
- ::{GUID}（GUIDは非空のB形式）
- 上記にバックスラッシュで区切った相対子要素を付加したもの

shell:別名の文字は文字・数字・空白・アンダースコア・ハイフンに限定する。
先頭・末尾の空白、空文字、制御文字・NUL、32768文字を超える入力、通常パス・UNC・相対パス、
http/https等のURI、別プロトコル、不正なGUIDは拒否する。
子要素は空区間・`.`・`..`・前後空白・末尾ピリオド・コロン・スラッシュ・引用符・
山括弧・パイプ・ワイルドカードを拒否する。
この文法は限定した安全な入力境界であり、すべてのShell拡張独自の解析構文への対応を主張しない。
個別の別名・CLSID・KnownFolder GUIDの固定許可リストは作成しない。

Argumentsは空文字のみ、WorkingDirectory/SourceShortcutPathはnullまたは空文字のみ、
WindowStateはNormal、ShortcutModeはReferenceのみ。管理者指定とその他の設定はLaunchRejected。
既存KnownFolderのGUID入力・設定・属性条件は維持する。

## 解決・属性確認・起動

ShellItemはSHParseDisplayNameでPIDLへ解決する。bind contextはnullで、独自の生成・実行は要求しない。
::{GUID}入力は、解析時だけshell:接頭辞を付加する。
当環境ではAppsFolderのCLSID配下の子要素が、裸の::{GUID}\子要素ではE_INVALIDARGとなり、
shell:::{GUID}\子要素では解決できたための一般的な名前空間アダプターである。
これはSHParseDisplayNameに渡す解析名の構成であり、Explorerのコマンドライン起動ではない。

PIDLはSHCreateItemFromIDListでIShellItemへ変換し、GetAttributesで判定する。
SFGAO_FOLDERが必須。SFGAO_LINKは拒否する。
ShellItemではさらにSFGAO_STREAMを拒否し、ファイルとフォルダー両方の属性を持つ
ストリームコンテナーも安全に区別できない対象として扱う。
通常ファイル・実行ファイル・AppsFolder内のアプリ項目を、属性確認前に実行しない。
KnownFolderは元のFOLDER必須・LINK拒否の条件のまま。

属性確認後に既存ShellExecuteExW境界を使用する。
SEE_MASK_IDLIST | SEE_MASK_NOASYNC | SEE_MASK_FLAG_NO_UI、明示的open、SW_SHOWNORMAL。
lpFile/lpParameters/lpDirectoryはnullで、runas・任意引数・パス変換は使用しない。
Shell起動要求が成功して戻った時点でacceptedとし、Explorer表示完了とは区別する。

仕様根拠:

- [SHParseDisplayName](https://learn.microsoft.com/en-us/windows/win32/api/shlobj_core/nf-shlobj_core-shparsedisplayname)
- [SFGAO](https://learn.microsoft.com/en-us/windows/win32/shell/sfgao)
- [ShellExecuteExW](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/nf-shellapi-shellexecuteexw)

## 共通化・スレッド・IPC

KnownFolderShellにOpenShellItem入口を追加し、STA作成、COM初期化/終了、PIDL所有・解放、
IShellItem属性確認とCOM参照解放、実行要求生成、例外伝播を小さなOpenCoreへ共通化した。
KnownFolderのSHGetKnownFolderIDListは従来と同じ引数のまま。
ItemLaunchServiceではPIDL対象の設定検証・accepted/failed/rejected変換を共有する。
エラーコード・ステータスの契約は維持する。

解決/属性HRESULTは既存KnownFolderResolutionExceptionで記録する。
E_INVALIDARG、FILE_NOT_FOUND、PATH_NOT_FOUNDはrejected/TargetNotFound、
ACCESS_DENIEDはrejected/AccessDenied、その他の失敗はrejected/LaunchRejected。
不正入力・不適用設定・不適切な属性はrejected/LaunchRejected。
起動時のWin32エラーはfailedとし、2/3=TargetNotFound、5=AccessDenied、
740=LaunchRejected、1223=UacCancelled、その他=LaunchFailed。
COM/IO等の管理例外も既存failed契約へ変換する。キャンセルは既存Dispatcherへ伝播する。

RunItemDispatchはShellItemもKnownFolderと同じ背景経路へ送る。
UI側でItems/Groupsのコレクションをコピーし、背景側は不変の設定recordを参照する。
STA処理・完了待機でUIをブロックしない。
EXE/Shortcut/URI/InternetShortcut/Folderの経路は維持する。
Appの終了待機、IpcV2DispatcherのrequestId予約・Busy・期限後キャッシュ・
別内容による再使用拒否は変更しない。任意解析名をIPCに直接渡す機能は追加しない。

## テストと実OSの確認

ShellItemLaunchTestsを追加した。既存KnownFolderDispatchTestsはKnownFolderの検証を残したまま
ShellItemのデータを追加し、同期イベントでShell境界を待機させる。
待機中のDispatcher応答、NEXT/PREV、未完了状態、Busy、成功/失敗、応答期限後の遅延結果、
実v2パイプの期限切れ、実v1ナビゲーション、サーバー停止後の資源所有と終了待機を検証する。
固定Sleepで成功を判定せず、期限付きイベント・awaitを使用する。

実OSの解決・属性確認で成功したフォルダー:

- shell:Downloads（実体フォルダー）
- shell:Profile（実体フォルダー）
- shell:Profile\Documents（実体フォルダーの子要素）
- shell:RecycleBinFolder（仮想フォルダー）
- shell:MyComputerFolder（仮想フォルダー）
- shell:AppsFolder（アプリ一覧フォルダー自体）
- ::{645FF040-5081-101B-9F08-00AA002F954E}（ごみ箱）
- ::{20D04FE0-3AEA-1069-A2D8-08002B30309D}（PC）

実OSのAppsFolderから列挙した先頭アプリを、shell:AppsFolder\アプリIDと
::{4234D49B-0245-4DF3-B780-3893943456E1}\アプリIDの両形式で解決し、
非フォルダーとしてLaunchRejectedになることを確認した。アプリは実行しない。
上記GUIDはテストデータだけに記載し、製品の識別子分岐には使用しない。

この環境のShellプロトコル解析では、実在する一部のEXEや.lnk子要素がFILE_NOT_FOUNDとなる。
初回テストの「属性拒否LaunchRejected」という期待との差異を調査し、
解析時の拒否と属性ゲートの拒否を分けた。
実在するEXE/フォルダー宛て.lnkを通常の解析APIで実PIDLに変換して、テスト用解決境界から
製品の同じ属性ゲートへ渡す追加検証でも、LaunchRejected・実行回数0を確認する。
テストで通常パスを解決する部分は注入用データ作成に限定し、製品の受付形式は緩めていない。

OSによる未知名・未知CLSID・不存在子要素の拒否、不正形式、不正設定、リンク属性、
FOLDERとSTREAMの併存、解決/属性HRESULT失敗、起動失敗、取消し、設定JSON往復も検証する。
Shell実行境界は差し替え、Explorerウィンドウは開かない。
旧ShellItem未対応テストは、未知列挙値・ShellItem経由の非名前空間入力の拒否へ置換し、
既存のItemNotFound/ItemDisabled/拒否応答/起動回数の検証を維持した。

関連範囲: ShellItemLaunchTests、KnownFolderLaunchTests、KnownFolderDispatchTests、
FolderLaunchTests、ShellTargetLaunchTests、ItemLaunchServiceTests、ShortcutLaunchTests、
IpcV2ProtocolTests、SettingsTests、IpcV2IntegrationTests.NativeRunItemValidGuidGetsExplicitRejectedNonNamespaceResponse。
全C#回帰・C++回帰・実Shell登録試験は今回実施しない。
JumpListは実登録を更新していないため復元不要。
通常settings.json/settings.json.bak/state.jsonは、前回の最終検証時スナップショットと一致を確認した。

## 既知の制限と変更範囲

Shell拡張・解析処理のCOM活性化や副作用を完全に防止できるとは主張しない。
判定はOS/拡張が報告する属性に依存する。すべてのCLSID・拡張・子要素構文の実機確認は未実施。
SFGAO_STREAMを持つコンテナーはShellItemでは保守的に未対応とする。
実ShellExecuteExWによるExplorer表示完了・長時間ネイティブリーク計測は未検証。
Shell APIが無期限停止するとUIは応答するが終了待機は続く。
異なるrequestIdの長時間処理は並行し得る。これらへの追加機能は実装しない。

変更ファイル:

- src/Launcher/ItemLaunchService.cs
- src/Launcher/KnownFolderShell.cs
- src/Launcher/RunItemDispatch.cs
- src/Launcher/ShellParsingName.cs（追加）
- tests/Launcher.Tests/ShellItemLaunchTests.cs（追加）
- tests/Launcher.Tests/KnownFolderDispatchTests.cs
- tests/Launcher.Tests/ItemLaunchServiceTests.cs
- tests/Launcher.Tests/IpcV2ProtocolTests.cs
- tests/Launcher.Tests/IpcV2IntegrationTests.cs
- docs/m3-c2c-2b.md（追加）

設定モデル、IPC v1/v2、C++ヘルパー、外部パッケージは変更しない。
UAC、設定編集UI、ドラッグ＆ドロップには着手しない。
HEAD・masterを維持し、変更は未ステージ・未コミット。commit/pushは行わない。

## 最終検証結果

| 検証 | Debug | Release |
|---|---|---|
| Launcher.Managed.slnビルド | 成功、警告0・エラー0 | 成功、警告0・エラー0 |
| 関連C#テスト | 421 PASS、失敗0、スキップ0 | 421 PASS、失敗0、スキップ0 |

TRXはartifacts/m3-c2c2b/related-Debug.trxとrelated-Release.trx。
最終TRXのerror/timeout/aborted/notExecutedも0。
git diff --checkを確認し、scripts/Export-ReviewDiff.ps1でreview.diffを再生成する。
review.diffはignoredのまま、内容を読まずサイズのみ報告する。

判定: **M3-C2c-2b PASS candidate**。
外部レビュー・全C#/C++回帰・コミットは次ターン。完了報告後に停止する。
