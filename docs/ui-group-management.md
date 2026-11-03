# 本体Fluent統合・グループ管理UI

2026-10-20（Asia/Tokyo）。開始：master / 745376bacc4c79f62d9f02c597e033143b894e85。
指示書の最終非空行INSTRUCTION_ENDを確認。変更は未commit・未push。

## 実装結果

.NET 10 WPF本体へMicrosoft純正FluentのDark/Light ResourceDictionaryを統合した。外部UI NuGet、Windows App SDK、ThemeMode APIや警告抑制は追加していない。標準タイトルバーを維持し、グループ・アイテム・閲覧専用詳細の3ペイン、上部の保存／変更を戻す／テーマ切替、下部の状態と既存JumpCommand確認ボタンを配置した。試作の仮データモデルは本体へコピーしていない。

追加と名前変更は小さな入力ダイアログで確定／キャンセルする。空白のみ・最大32768文字・グループ最大1000件などは既存GroupController/SettingsValidationの規則を使用する。重複名は許可し、既存Guidは保持する。名前の前後空白を勝手に除去しない。

既存モデルは1グループ以上・有効なActiveGroupIdを要求するため、最後のグループ／最後の有効グループの削除は理由を表示して拒否する。所属アイテムがある場合も件数と未対応の移動が必要なことを説明して拒否する。空グループだけ確認後に削除できる。アイテムの暗黙削除・移動はない。追加・削除時のグループOrderの正規化は既存APIに従い、名前変更ではOrderを保持する。

## Draft・保存・Shellの順序

1. GroupEditorが現在のimmutable設定から別のGroupControllerを作る。UI編集はこのDraftにのみ適用する。
2. グループの閲覧選択は保存対象のActiveGroupIdから独立する。追加後は新Guidを選択し、削除後は残る有効なグループへ表示を戻す。
3. 保存直前に、編集開始後にlive側のグループ／アイテム等が変わっていないか検査する。NEXT/PREVによるActiveGroupIdだけの変更は、最新GuidがDraftにも残る限り取り込む。削除済みなら既存RemoveGroupの有効な候補を使う。
4. JumpListService.SaveGroupEditsは全体validationとグループ以外の変更禁止を検査し、既存JsonSettingsStore.Saveへ渡す。保存先はAppが従来どおり組み立てたStoreであり、UIはパスを変更しない。
5. 保存失敗・例外ならlive・Shellを変更せず、Draftを残す。保存成功時にliveへ確定し、既存のJumpList生成／apply境界を通じて更新する。
6. Shellだけが失敗した場合は「設定は保存済み・JumpList更新失敗・Shell状態未確認」を表示する。ディスク保存まで失敗したと偽らず、保存済みデータを巻き戻さない。

既存NEXT/PREVの「Shell確定後に保存失敗してもruntimeを巻き戻さない」契約は変更していない。UI保存用の連携だけを追加した。内部モデルの一括確定には小さなinternalメソッドを追加した。

「変更を戻す」は追加・名前変更・削除をまとめて現在のliveへ戻し、ファイルに書き込まない。終了確認は保存／破棄／キャンセル。Appの既存ClosingでIPCやworkerの停止を開始する前に確認し、キャンセル・保存失敗なら停止を開始しない。既存の非同期停止処理は維持した。

## データ保護

本番設定・Shell登録・本体Appの通常起動は使用していない。既存Storeのvalidation、4MiB上限、同一ボリュームの一時ファイル、flush、File.Replace、前世代.bakを再利用した。不正・将来schema・読取失敗を空設定に変えて保存する処理は追加していない。既存項目と全フィールド、Guid、所属を保つことを検査した。

開始時にdirtyだったMainWindowと未追跡SettingsOverviewは、その内容を基準として変更した。scripts/Test.ps1、P2b-A関連、元のM3-D1文書・テスト等は保持。Native JumpCommand、Job/Mock、R2/R12、identity manifest、Build Contract、IPC方式、既存Shell登録方式は変更していない。通常のGit indexは変更していない。

## Build・テスト

ReleaseのManagedビルドと関連テスト：警告0・エラー0、**145 PASS / 0 FAIL / 0 SKIP**。

| テスト | 件数 | 検査内容 |
|---|---:|---|
| GroupEditorTests（新規） | 21 | Draft隔離、追加／名前／削除／キャンセル、名前上限・重複、保存と再読込、backup、実ファイル置換失敗、破損保護、再試行、Active整合、競合、Shell失敗、再入抑止 |
| SettingsOverviewTests（既存M3-D1） | 36 | GUID閲覧、順序・空状態、disabled、Activeと閲覧の分離 |
| SettingsTests | 66 | validation、ロード失敗、atomic保存、移行、破損・backup保護など |
| GroupManagementTests | 16 | 既存グループAPI・データ上の連携。applyは代替処理 |
| JumpListPersistenceTests（実IPC要求の1件を除外） | 6 | 既存NEXT/PREVのcommit・保存失敗契約を維持 |

```powershell
dotnet build Launcher.Managed.sln -c Release /p:SkipNativeBuild=true
$filter = 'FullyQualifiedName~GroupEditorTests|FullyQualifiedName~SettingsOverviewTests|FullyQualifiedName~SettingsTests|FullyQualifiedName~GroupManagementTests|(FullyQualifiedName~JumpListPersistenceTests&FullyQualifiedName!~SaveExceptionStillReturnsExistingIpcSuccessResponseForNextAndPrevious)'
dotnet test tests/Launcher.Tests/Launcher.Tests.csproj -c Release /p:SkipNativeBuild=true --filter $filter --logger 'trx;LogFileName=ui-groups-final.trx' --results-directory artifacts/ui-group-management
```

TRXは`artifacts/ui-group-management/ui-groups-final.trx`。全回帰・WpfLifecycle・実IPC・P2b-A・Job/Mock・実アイテム実行は未実施。既存のRelease版JumpCommand.exeを再利用し、Nativeの再ビルド・実行は行っていない。

## 実画面の確認と安全な再確認方法

本体Appは通常起動でShell登録・設定移行を行うため起動しなかった。`artifacts/ui-group-management/preview/`に約45行の開発専用ホストを置き、**本体のMainWindow**、本体のGroupEditor・GroupController・JsonSettingsStore・JumpListServiceを実行した。差し替えたのはShell apply境界だけ。Launcher.App.OnStartup・AppIdentity・実Shell・IPC・本番Storeは起動しない。JumpCommand確認ボタンもこのホストでは無効化する。この補助ホストは無視対象artifacts内にあり、製品sourceやreview.diffには含めない。

隔離保存先：`artifacts/ui-group-management/preview-data/settings.json`。未作成時のみテストデータを初期化し、既存データのロード失敗時は拒否する。

```powershell
dotnet build artifacts/ui-group-management/preview/UiPreview.csproj -c Release /p:SkipNativeBuild=true
& .\artifacts\ui-group-management\preview\bin\Release\net10.0-windows\UiPreview.exe
```

実画面で確認済み：日本語、Dark/Light、一覧／詳細と空状態、追加ダイアログ表示、空入力のエラー、入力ダイアログのキャンセル、空グループ削除の確認とDraft反映、「変更を戻す」による削除の復元、保存・未保存状態解除、.bak生成、4アイテム維持、再起動後の削除維持、Tab移動、最大化後の3ペイン、通常終了。最初に操作ボタンの幅不足を見つけ、最終版で修正・再表示確認した。長い名前でヘッダーやActive表示が画面を押し出さないよう省略表示を使う。

未確認：追加・名前変更の**ダイアログ文字入力から完了まで**、Enter/Escapeの正しい対象での操作、閉じる時の保存／破棄／キャンセル全分岐、実画面の保存失敗表示、狭幅へのドラッグ縮小・長名の狭幅実画面、複数DPI。本体Appの非同期Closing＋実IPCの同時動作も実行していない。名前入力の自動操作では所有ダイアログの要素を操作ツールが対象にできず、親Window宛てのキー入力が追加ダイアログを重ねて開く挙動を観測した。閉じて回復したが、これを正常なEnter確認とは扱わない。データは変わらなかった。機能・保存失敗・再読込等のUnit Test結果と、GUI全経路の確認を区別する。

人間の再確認は上記の隔離ホストで行う：追加→日本語名→確定→新グループの選択、名前変更→長名→確定、保存→再起動、変更を戻す、所属アイテムがあるグループの削除拒否、終了時の3択を順に確認する。本番Storeを使う必要がある確認は、別途バックアップとユーザーの明示確認後に実施する。

## Self-contained publish

win-x64 publish成功。現時点の配布フォルダーは約 **148.20 MiB / 420ファイル**（ライセンス通知・PDB・言語資源等を含む）。保存先は`artifacts/ui-group-management/publish`。

```powershell
dotnet publish src/Launcher/Launcher.csproj -c Release -r win-x64 --self-contained true /p:SkipNativeBuild=true -p:PublishSingleFile=false -p:PublishTrimmed=false -o artifacts/ui-group-management/publish
Copy-Item artifacts/native/x64/Release/JumpCommand.exe artifacts/ui-group-management/publish/JumpCommand.exe
```

既存buildのCopyターゲットはpublishへの包含を保証しないので、Release版の既存helperを明示的にコピーした。さらにdumpbin /dependentsで確認したMSVCP140 / VCRUNTIME140 / VCRUNTIME140_1等の既存依存に対し、インストール済みMSVC Redist 14.51.36231のx64/Microsoft.VC145.CRTのRelease DLLをapp-local同梱した。debug_nonredistやSystem32からのコピーはしていない。既存ビルド設定は変更していない。再生成時もCRTとlicensesを同梱する必要がある。

.NET/WindowsDesktop 10.0.12のLICENSE・第三者通知、Visual StudioのRedist参照・第三者通知・公式再配布ページをlicensesへ同梱した。追加UI NuGet0件、assetsのlibrariesは空。Windows App SDK依存追加なし。利用者側のRuntime手動導入を不要にする構成だが、**通常の配布EXE起動・クリーンWindows検証は未実施**。単一EXE化・インストーラーも対象外。

公式根拠：[Fluent辞書方式](https://github.com/dotnet/wpf/blob/main/Documentation/docs/using-fluent.md)、[Visual Studio 2026再配布リスト](https://learn.microsoft.com/en-us/visualstudio/releases/2026/redistribution)、[VC++再配布方法](https://learn.microsoft.com/en-us/cpp/windows/redistributing-visual-cpp-files)。app-local CRTの更新はアプリ配布側で対応する必要がある。

## 変更ファイルとレビュー範囲

- `src/Launcher/App.xaml`
- `src/Launcher/App.xaml.cs`
- `src/Launcher/MainWindow.xaml`
- `src/Launcher/MainWindow.xaml.cs`
- `src/Launcher/SettingsOverview.cs`
- `src/Launcher/GroupController.cs`
- `src/Launcher/JumpListService.cs`
- `src/Launcher/GroupEditor.cs`
- `src/Launcher/GroupNameDialog.xaml`
- `src/Launcher/GroupNameDialog.xaml.cs`
- `tests/Launcher.Tests/GroupEditorTests.cs`
- `docs/ui-group-management.md`

review.diffはrepo rootに置く。既存のExport-ReviewDiff.ps1は全dirtyを含めるため今回は使わない。作業開始前の上記既存source（M3-D1を含む）を独立GIT_INDEX_FILEへ取り込み、git write-treeした作業前treeを基準とする。生成時も一時indexに上記12pathだけを追加し、基準treeからのbinary diffを出力する。P2b-A、scripts/Test.ps1、既存未追跡テストや過去review差分は含めない。

基準treeのID：`artifacts/ui-group-management/baseline-tree.txt`。レビュー生成・検証用の独立index：`artifacts/ui-group-management/review.index`。通常indexは前後の一致を検査する。diffを読む／head・tailを表示する／ハッシュを計算する操作は行わず、生成後はサイズのみ取得する。独立indexを基準treeに戻してgit apply --check --cachedで検証する。これはHEAD差分ではなく、**今回の作業開始時点に重ねる差分**である。

## 残事項

上記GUI未確認経路と本体通常起動・実Shell更新・実IPCとの統合動作、クリーン環境の配布確認を別途行う。P2b-Aの完了はその前提にしていない。次のUI候補はアイテム追加・編集・削除と並べ替えであり、今回実装していない。

最終レビュー結果：今回の12pathだけを含むreview.diffを生成し、独立indexでのgit diff --checkとgit apply --check --cachedが成功。通常indexのバイト一致を確認した。review.diffの内容読取・ハッシュ計算はしていない。
