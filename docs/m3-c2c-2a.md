# M3-C2c-2a: KnownFolder起動対応

作業日: 2026-10-14（JST）。終端マーカー確認済み。
開始時は master、HEAD `d2573f87aac2112f00c7df0c5e46bcfd08685ec6`、作業ツリー Clean。

## 解決・起動方式

既存 LauncherItem の TargetType.KnownFolder と Target を使用する。
Target は非空のGUID文字列（D形式、または波括弧付きB形式）に限定する。
空白、制御文字、空GUID、名前、パス、shell:、::{CLSID} は受け付けない。
製品コードに特定のKnownFolder GUIDや固定許可リストはない。

登録済みアイテムのIdを検索し、有効なアイテム・グループであることを確認した後、
設定内のKnownFolder GUIDを SHGetKnownFolderIDList（flags=0、現在ユーザー）でPIDLへ解決する。
SHCreateItemFromIDList / IShellItem.GetAttributesで SFGAO_FOLDER を確認し、
非フォルダーと SFGAO_LINK を持つオブジェクトを拒否する。
ファイルシステムパスへの変換・explorer.exeの文字列起動は行わない。

ShellExecuteExW に lpIDList、明示的なopen動詞、SW_SHOWNORMALを渡す。
SEE_MASK_IDLIST | SEE_MASK_NOASYNC | SEE_MASK_FLAG_NO_UI を指定し、
lpFile / lpParameters / lpDirectory はnull。runasは指定しない。
ShellExecuteExWが成功した時点でacceptedを返し、Explorer表示完了とは区別する。
SEE_MASK_NOASYNCはShell起動要求を完了させるための指定であり、表示完了待機ではない。

IPCがMTAスレッドから呼び出す場合にも対応するため、専用の短命STAスレッドで
CoInitializeEx（APARTMENTTHREADED | DISABLE_OLE1DDE）、解決、属性確認、起動を行う。
PIDLをMarshal.FreeCoTaskMemで解放し、IShellItemをFinalReleaseComObjectで解放する。
成功・失敗・取消しでfinallyを通し、COM初期化に成功した呼出しとCoUninitializeを対応させる。
SEE_MASK_NOCLOSEPROCESSは指定せず、プロセスハンドルを取得しない。
途中でキャンセルされても実行中のネイティブ処理を強制中断せず、処理終了まで所有権を保持する。

API仕様の根拠:

- [SHGetKnownFolderIDList](https://learn.microsoft.com/en-us/windows/win32/api/shlobj_core/nf-shlobj_core-shgetknownfolderidlist)
- [ShellExecuteExW](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/nf-shellapi-shellexecuteexw)
- [SHELLEXECUTEINFO](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/ns-shellapi-shellexecuteinfoa)
- [SFGAO](https://learn.microsoft.com/en-us/windows/win32/shell/sfgao)
- [PIDLの解放](https://learn.microsoft.com/en-us/windows/win32/api/shlobj_core/nf-shlobj_core-ilfree)

## モデル・起動設定・IPC

設定スキーマはv1のまま。LauncherSettings、TargetType、設定保存形式は変更しない。
KnownFolderの設定は既存JSONオプションで往復するテストを追加した。
Argumentsは空文字のみ、WorkingDirectory / SourceShortcutPathはnullまたは空文字のみ、
WindowStateはNormalのみ、ShortcutModeはReferenceのみ。
管理者実行、その他の値、未知の列挙値、Arguments=nullは明示的にLaunchRejectedとする。

IPCは既存のRunItem/itemIdのみ。KnownFolder GUIDをItemIdとして直接渡しても
登録アイテムでなければItemNotFoundとなる。任意のパス・GUIDを渡すプロトコルは追加しない。
既存IpcV2Dispatcherの完了結果キャッシュ、処理中Busy、別内容によるrequestId再利用拒否を維持する。
既存EXE・Shortcut・URI・InternetShortcut・Folderの製品処理は変更しない。

## エラー契約

不正GUID、起動設定、非フォルダーはrejected / LaunchRejected。
OS解決・属性確認のHRESULTは既存コードへ変換する。
E_INVALIDARG、FILE_NOT_FOUND、PATH_NOT_FOUNDはrejected / TargetNotFound、
ACCESS_DENIEDはrejected / AccessDenied、その他はrejected / LaunchRejected。
HRESULTをログに残す。

Shell起動のWin32エラーはfailedとして、2/3=TargetNotFound、5=AccessDenied、
740=LaunchRejected、1223=UacCancelled、その他=LaunchFailed。
COM・IO等の例外はfailed / LaunchFailed（UnauthorizedAccessExceptionはAccessDenied）。
キャンセルは握りつぶさず既存DispatcherのTimeout処理へ渡す。

## 対応と確認範囲

OSが解決でき、直接のフォルダー属性を持つKnownFolderを一般的に扱う。
未登録、利用できないKnownFolder、非フォルダー、Shellリンクは拒否する。
環境で実際に解決・属性確認できたGUIDは以下のとおり。

| KnownFolder | GUID | 実OS解決・属性確認 |
|---|---|---|
| ユーザープロファイル（実体フォルダー） | 5E6C858F-0E22-4760-9AFE-EA3317B67173 | Debug/Release PASS |
| PC（仮想フォルダー） | 0AC0837C-BBF8-452A-850D-79D08E667CA7 | Debug/Release PASS |
| ネットワーク（仮想フォルダー） | D20BEEC4-5CA8-4905-AE3B-BF251EA09B53 | Debug/Release PASS |

これらのGUIDはテストデータだけに記載し、製品分岐には使用しない。
未登録GUIDは実APIでTargetNotFoundになることを確認した。
テスト内だけで実DLLファイルのPIDLを作成し、製品の属性確認が非フォルダーを拒否することも検証した。
テストのPIDL生成用SHParseDisplayNameは製品の起動経路には存在しない。

## ビルドと関連テスト

| 検証 | Debug | Release |
|---|---|---|
| Launcher.Managed.sln | 成功、警告0・エラー0 | 成功、警告0・エラー0 |
| C++ヘルパー・テストプロジェクトのビルド（x64） | 成功 | 成功 |
| 関連C#テスト | 325 PASS、失敗0、スキップ0 | 325 PASS、失敗0、スキップ0 |

関連範囲はKnownFolderLaunchTests、FolderLaunchTests、ShellTargetLaunchTests、
ItemLaunchServiceTests、ShortcutLaunchTests、IpcV2ProtocolTests、SettingsTestsと、
IpcV2IntegrationTests.NativeRunItemValidGuidGetsExplicitUnsupportedShellItemResponse。
最終結果TRXはartifacts/m3-c2c2a/related-Debug.trxとrelated-Release.trx。

単体・パイプテストではShell実行境界を置換し、Explorerウィンドウを開かない。
実OSの解決・属性確認を通した成功・失敗応答と、同じrequestIdでの実行回数1回、
処理中の重複拒否、GUID形式、起動設定、管理者拒否、設定JSON往復を確認した。
旧KnownFolder未対応テストはShellItemへデータを更新し、既存の拒否Assertを維持した。
KnownFolderの不正名前・パス等は新しい拒否テストで検証する。

未検証: 実ShellExecuteExWによるExplorer起動・表示完了、上記3種類以外のKnownFolder、
環境ごとのリダイレクト・利用不能KnownFolder、ネイティブ資源のリーク計測。
全C#回帰およびC++テスト実行は今回行わない。
Explorer再起動、ピン留め、レジストリ変更、JumpList登録更新は行っていない。

## 変更ファイル・最終状態

- src/Launcher/ItemLaunchService.cs
- src/Launcher/KnownFolderShell.cs（追加）
- tests/Launcher.Tests/KnownFolderLaunchTests.cs（追加）
- tests/Launcher.Tests/ItemLaunchServiceTests.cs
- tests/Launcher.Tests/IpcV2ProtocolTests.cs
- tests/Launcher.Tests/IpcV2IntegrationTests.cs
- docs/m3-c2c-2a.md（追加）

新規依存パッケージ、C++製品コード、IPCプロトコル、設定編集UIの変更なし。
HEADは開始時のまま。変更は未ステージ・未コミット。commit/pushは行わない。
git diff --checkを確認し、scripts/Export-ReviewDiff.ps1でreview.diffを生成する。
review.diffはignoredのまま、内容を読まずサイズのみ報告する。

判定: **M3-C2c-2a PASS candidate**。
外部レビュー・全回帰・コミットは次ターン。一般的Shell名前空間とUACには着手しない。

## M3-C2c-2a-R1: KnownFolder起動時のUIブロック解消

2026-10-14（JST）。R1指示書の終端マーカー確認後に着手。
master、HEAD `d2573f87aac2112f00c7df0c5e46bcfd08685ec6`、既存7ファイルの未コミット変更を確認し保持した。

### 原因と修正

AppのRunItemはWPF Dispatcher上から同期的にItemLaunchServiceを呼んでいた。
KnownFolderShellはSTAスレッドを作成するが、呼出し元がThread.Joinで待つため、
解決・属性確認・Shell起動の遅延がそのままUI停止につながっていた。

Appに狭いRunItemDispatch境界を追加し、KnownFolderだけをUI外へ移した。
UI Dispatcher上では設定を取得し、Items/Groupsのコレクションをコピーする。
各要素は不変の設定recordでWPFオブジェクトを含まない。
バックグラウンド側はコピー済みLauncherSettingsのみ参照し、GroupControllerを参照・変更しない。

新しいKnownFolder経路:

1. 既存IpcV2DispatcherがrequestIdを処理中として予約する。
2. App → RunItemDispatch → WPF Dispatcherで設定スナップショットを作成する。
3. awaitされるTask.RunがItemLaunchService.Launchを実行する。
4. KnownFolderShellの専用STAでCOM初期化・PIDL解決・属性確認・Shell起動を行う。
5. Thread.JoinによるSTA完了待機はバックグラウンドスレッド上で行う。
6. ネイティブ資源解放後に結果を返し、既存IpcV2Dispatcherが結果をキャッシュする。

EXE、Shortcut、URI、InternetShortcut、Folderは従来どおりUI Dispatcherから同じ起動サービスを呼ぶ。
NEXT/PREVのChangeGroup、JumpList更新、UI更新も従来のDispatcher経路を維持する。
KnownFolderShell、ItemLaunchService、IpcV2Dispatcher、IPC v1/v2プロトコルのR1変更はない。
STA・COM・PIDLの所有権、解放、エラー分類を前段実装から維持した。

### 応答期限・終了待機

Task.Runは投げっぱなしにせず、戻り値をUnwrap/awaitして既存IPC処理へ返す。
Shellが戻る前にacceptedを返さない。
既存DispatcherのWaitAsyncによる応答期限は起動処理の寿命とは独立している。
期限後も実行中のrequestIdはBusyとなり、後で返る成功・失敗を既存キャッシュへ反映する。
別内容による同じrequestIdの再使用は引き続きInvalidRequestId。

RunItemDispatchは起動処理の寿命だけを追跡する。エラーは元のIPC処理へ伝播し、
寿命マーカーはfinallyで完了させる。マーカー自身でエラー分類を変更しない。
WindowClosingは従来の両サーバー停止をawaitした後、RunItemDispatch.StopAsyncをawaitする。
サーバー停止が例外になってもfinallyで起動処理終了を待つ。
応答期限や停止トークンでネイティブ処理の資源を早期解放せず、プロセス終了も先行させない。
停止開始後の新規RunItemはNotReadyとして起動を開始しない。

### 追加検証

KnownFolderDispatchTestsの11件を追加した。
実WPF DispatcherをSTAスレッドで実行し、製品のRunItemDispatchを使用する。
実OSでKnownFolderをPIDLへ解決した後、差し替えShell境界を同期イベントで待機させる。
Explorerは実行せず、固定Sleepで成功を判定しない。

- Shell待機中のDispatcher応答、MainWindow.ChangeGroupによるNEXT/PREV、JumpList ApplyのUI所有を確認。
- Shellが戻る前の未完了、同一requestIdのBusy、実行回数1回を確認。
- 成功/失敗と応答期限取消しの4組合せで、遅延結果のキャッシュと二重実行防止を確認。
- 期限後のStopAsyncが完了せず、Shell解放後に完了することを確認。
- 実v2パイプの応答タイムアウト、再接続時のBusy、待機中の実v1 NEXT/PREVを確認。
- 両サーバーの停止後にもShell処理の所有権が残り、解放後に成功結果がキャッシュされることを確認。
- 既存5起動種別が同じUIスレッドから従来の起動境界へ到達することを確認。
- 事前キャンセル要求がShellを開始せず、終了待機を妨げないことを確認。

最初の実パイプテストは、テスト側の既定Header読取期限1秒がサーバー応答期限2秒より短く、
応答期限を観測する前にFrame read deadline expiredとなった。
テストクライアントのHeader/Payload期限を8秒に修正した。製品の期限・IPCコードは変更していない。

関連範囲は前段の起動・設定テストに加え、KnownFolderDispatchTests、IpcV2IntegrationTests、
WpfLifecycleTests、JumpListLogicTests、JumpListPersistenceTests、GroupManagementTests。
全C#回帰・C++全回帰は実行しない。既存WPF試験に必要なJumpList登録更新だけを実施する。
Explorer再起動、ピン留め、レジストリの直接変更は行わない。

### R1変更ファイルと未検証事項

- src/Launcher/App.xaml.cs
- src/Launcher/RunItemDispatch.cs（追加）
- tests/Launcher.Tests/KnownFolderDispatchTests.cs（追加）
- docs/m3-c2c-2a.md（本節を追加）

前段7ファイルの変更を保持し、作業ツリーの変更は合計10ファイルとなる。
設定モデル、外部依存、IPCプロトコル、C++ヘルパー、自動復旧、単一インスタンス制御の変更なし。
実Explorer表示、すべてのKnownFolder、ネイティブ資源のリーク計測は前段同様に未検証。
Shell APIが無期限に停止した場合、UIは応答するがアプリ終了待機は続く。
ネイティブ資源の早期解放を避けるため、今回の修正では強制中断を追加しない。
全回帰・外部レビュー・コミットは次ターン。commit/pushは行わない。

### R1最終検証結果

| 検証 | Debug | Release |
|---|---|---|
| Launcher.Managed.slnビルド | 成功、警告0・エラー0 | 成功、警告0・エラー0 |
| 関連C#テスト（追加11件を含む） | 427 PASS、失敗0、スキップ0 | 427 PASS、失敗0、スキップ0 |

TRXはartifacts/m3-c2c2a-r1/related-Debug.trxとrelated-Release.trx。
C++製品・テストプロジェクトはR1で変更せず、再ビルド・全回帰実行は行わない。
git diff --checkを確認し、Export-ReviewDiff.ps1で前段とR1を含むreview.diffを再生成する。
HEADは `d2573f87aac2112f00c7df0c5e46bcfd08685ec6`、masterのまま。
ステージ変更なし、既存5ファイルの未ステージ変更・新規5ファイルを保持する。

判定: **M3-C2c-2a-R1 PASS candidate**。
報告後に停止する。外部レビュー・全回帰・コミットは次ターン。
