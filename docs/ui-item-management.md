# アイテム管理 UI（2026-10-23）

## 2026-11-04：追加ボタンDropと新規候補の中央仮表示

「アイテム追加」ボタンも一覧領域と同じPreviewDragOver／PreviewDropを使用する。通常クリックは空の新規入力のまま。既存TryReadDropとItemTargetSelectionの判定を共用し、対応対象はCopy、非対応・複数件はNoneと既存の日本語メッセージで示す。削除・上下移動ボタンはDrop対象へ拡大しない。DropからClickを呼ばず、イベントをHandledにして候補生成の重複を防ぐ。

クリック／Dropで生成したItemEditDraftは、中央一覧の先頭に「新規・編集中」のUI専用行として重ね、同じGUIDを選択する。空名は「新規アイテム（名前未入力）」と表示するが、保存時の必須検証は維持する。名前・種類等の変更は既存Changed通知を受けて同じ行のPropertyChangedで更新し、入力ごとに一覧を再構築しない。Fluentの背景とラベルで区別し、新しいアニメーションは使わない。

仮表示はLauncherItemや保存スキーマへ追加する状態ではない。共有Draftへ未反映の間は上下移動を無効にし、「下書きに反映」または既存の正常な選択切替で取り込まれた後は「新規・未保存」と表示する。実設定に同じGUIDが存在するかで未保存追加を判定するため、他のアイテムへ移ってもラベルを保持し、複数の未保存追加も区別できる。反映時に同一GUIDを二重表示しない。

不正入力で選択を切り替えようとした場合は、既存AcceptItemの拒否経路で候補と入力・選択を保持する。「この項目を戻す」で編集中候補だけを消し、他の共有Draft変更は残す。「変更を戻す」は候補と共有Draftの未保存変更を取り消し、保存済み項目は残す。未反映候補の削除は既存のIsNew分岐で仮表示を破棄し、設定上の項目削除を行わない。

上部保存はAcceptItem→既存GroupEditor／JumpListServiceを使用する。保存失敗時は同じGUIDの未保存行と入力を保持して再試行できる。設定保存が成功すれば新規ラベルを外す。後続Shell更新だけが失敗しても保存済みを未保存へ戻さない。ActiveGroupId、別グループ、既存の並べ替え、対象判定・参照・手入力は従来どおり。

正式Dev配備とExplorer Dropでの登録成功はユーザー報告として記録する。この修正の実画面（追加ボタンへの実Drop、選択・フォーカス、Light/Darkの識別）はNOT_TESTED。非表示WPFの合成イベント・Unit/Mockを実GUI確認へ転用しない。

## 2026-11-04：ドロップ・参照による登録候補の入力

中央一覧（空の一覧・既存項目の上を含む）へExplorerから1件をドロップすると、現在閲覧中のグループの新規候補を右ペインへ表示する。EXEはExecutable、.lnkはShortcut、.urlはInternetShortcut、フォルダーはFolderとして判定し、新規候補の名前はファイルの拡張子を除いた名前／フォルダー名から入力する。大文字小文字、日本語・空白を含むパスに対応する。

右ペインの「ファイル参照…」「フォルダー参照…」も同じItemTargetSelection判定を使用する。Microsoft.Win32の標準ダイアログを使い、.lnkのリンク先を返さない設定にしている。参照キャンセルは入力バッファを変更しない。既存項目の参照ではTarget・TargetTypeだけを変更し、名前・GUID・所属・順序・引数・作業ディレクトリ・アイコン等を保持する。不適合な設定は従来の検証で表示し、「使わない起動設定を解除」で明示的に解除できる。新規候補のShortcutModeは従来のReference既定値を使う。

存在と通常の絶対パス・属性・対応拡張子を検査するだけで、ファイル内容・.lnkのリンク先・.url内部を読み込まず、対象を実行しない。ドロップ効果はCopyだけを使用し、実ファイルを移動・コピー・削除しない。複数件は先頭を採用せず全件拒否する。.bat/.cmd/.ps1/.txt/.dll等、URLドラッグ、仮想ファイル、Shell特殊オブジェクト、異常パスやアクセス失敗は理由を表示して拒否する。

対象の検証後、既存のAcceptItemで編集中の入力をDraftへ保持してから候補を作る。不正な編集中入力を取り込めない場合はドロップを拒否し、元の入力と既存グループ・並べ替えDraftを保持する。新規候補のGUID・所属・末尾Orderは既存のItemEditDraft.Create／GroupController.AddItemへ任せ、ActiveGroupIdを変更しない。

候補は即時登録・保存・Shell更新しない。名前や引数等を編集して「下書きに反映」→上部の「保存」で確定し、上部の「変更を戻す」で取消可能。既存の上部保存による入力取り込みも維持する。起動対象の直接入力・コピー＆ペーストでは自動判定しない。Uri／KnownFolder／ShellItemの自由入力と検証も維持する。保存スキーマ・IPC・native・配備処理は変更しない。

隔離ビルド・限定Unit/Mockと実GUIの確認は区別する。実Explorer Drop、標準ダイアログ操作、狭い画面での表示と実Shell反映はNOT_TESTED。今回のテストでは非表示のWPF部品内で新規候補生成と既存入力の保護を確認するが、実画面確認には代用しない。

## 2026-11-04：同一グループ内の表示順変更

中央一覧の「上へ移動」「下へ移動」で選択アイテムを隣と入れ替える。先頭の上、末尾の下、未選択・空・1件だけのグループ、新規アイテムの入力中は該当操作を無効にする。移動後も同じGUIDを選択する。

編集入力は既存の検証を通してから共有Draftへ取り込む。不正入力は移動を止めて保持する。移動後は入力バッファを新しいOrderで作り直す。確認ダイアログや即時保存・Shell更新は行わない。

既存GroupController.ReorderItemsを利用し、表示順（Order→Id）の隣同士を交換して対象グループだけのOrderを0から採番する。GUID・所属・その他の設定フィールド・別グループ・ActiveGroupIdを維持する。Stable/Dev共通でスキーマv1を変更しない。

上部の「保存」「変更を戻す」を共用し、保存失敗時はDraftを保持する。保存後のShell失敗は従来どおり別表示する。保存した順序は再読込と既存JumpTask生成へ反映する。通信方式、Next/Previous/RunItemの引数は変更しない。

今回の隔離ビルド・限定Unit/Mock検証と、通常Windowsの実UI確認は区別する。上/下ボタンの実画面での状態・クリック後の選択維持・実Shell反映はNOT_TESTED。以下は2026-10-23時点の実装記録であり、「並べ替え未追加」の記述はその時点の範囲を示す。

開始時点: master / 745376bacc4c79f62d9f02c597e033143b894e85。既存の未コミット・未追跡ファイルを保持し、その内容を開始時点として今回分だけ変更した。commit / push は実施していない。

## 操作と保存

3ペインとMicrosoft純正Fluentを維持。中央で追加・選択・削除、右で編集する。一覧に名前・既存の共通アイコン・種類・公開状態を表示する。実ファイルのアイコン抽出や選択ダイアログは追加しない。

名前、説明、種類、起動対象、有効状態、管理者実行、引数、作業ディレクトリ、ウィンドウ状態、ShortcutMode、元リンク、IconMode・パス・リソース番号を設定できる。種類に無関係な欄は無効化する。

右ペインは共有設定Draft内の入力バッファ。選択変更、下書きへの反映、上部の保存で検証して共有Draftに取り込む。通常の選択変更では確認ダイアログを出さない。不正な入力は選択変更・保存を止め、入力を保持する。種類変更だけで旧設定を消さない。「使わない起動設定を解除」の明示操作で不要な起動設定を解除できる。アイコン・説明・ID・所属・順序を自動初期化しない。

上部の「保存」は入力バッファも取り込み、既存GroupEditor → JumpListService.SaveEdits → JsonSettingsStoreの経路でグループとアイテムを一括保存する。既存スキーマv1を維持する。保存失敗はDraftを保持する。永続化成功後だけJumpList変換を行う。保存後のShell失敗は保存失敗と区別する。

上部の「変更を戻す」は未保存のグループ変更・追加・編集・削除・入力バッファをすべて破棄する。右の「この項目を戻す」は現在の入力バッファだけを共有Draftの状態に戻す。下書きに反映済みの全変更を戻すには上部を使う。未保存入力も既存の終了確認対象に含める。

削除は対象名を表示して確認する。保存前の既存アイテム削除は全体キャンセルで復元できる。追加は新規Guid、所属は選択グループ、Orderは既存AddItemで末尾に採番する。編集・削除で他項目を並べ直さない。空グループと削除後の選択を処理する。閲覧選択ではActiveGroupIdを変えない。

## TargetType

| 種類 | 入力と制約 |
|---|---|
| Executable | 絶対.exeパス。引数・絶対作業ディレクトリ・起動状態・管理者実行 |
| Shortcut | 絶対.lnkパス。Reference。管理者実行は実行側の既存制約に従う |
| InternetShortcut | 絶対.urlパス |
| Uri | 実行側と共通の絶対URI構文検証。スキームを独自制限しない |
| Folder | 絶対フォルダーパス |
| KnownFolder | 空でないGUID、D/B形式。実解決は起動時 |
| ShellItem | 既存ShellParsingNameの検証を使用 |

ファイル・フォルダーの存在は保存条件にしない。非Executableでは引数・作業ディレクトリ・起動状態上書きを認めない。Importは既存実行側が未対応のため、変更時に理由を表示して保持し、暗黙にReferenceへ変換しない。未変更のImport項目は他項目・グループの保存でそのまま保持する。

## JumpListとの整合

既存M2変換は4個のサンプルのみ掲載していたため、新規項目と実行設定を変更した項目は既存Nativeの `--run-item GUID` に変換する。変更していないサンプルの直接起動を維持する。公開無効・無効グループの項目を掲載しない。アイコン設定と表示名・説明を変換に反映する。Native/IPCのソースや契約は変更しない。

AppIdentity、チャンネル定義、Shell有効判定は変更しない。未登録Devとtest scopeでは既存AppのShell無効化が適用される。テストダブルによる変換確認は実ShellのPASSではない。

## 検証結果

- Dev Debug / Release: scripts/Build.ps1、いずれも警告0・エラー0。
- Dev Release: scripts/Test-Channel.ps1 -NoBuild、managed 228件、Native 38件、すべてPASS。
- 追加したItemEditorTestsは38ケース。7種類の追加・編集・保存・再読込・削除、ID一意性、所属/Order/既存フィールド保持、型変更、入力エラー、保存失敗/例外、グループ混在キャンセル、最新ActiveGroupId維持、JumpTask変換を検証。
- 実画面: test scope d18ac685ad2c43c99ef71aee0acd596a のDevだけで実施。追加、空入力エラー、保存、選択、グループ閲覧、編集の取消と保存、削除確認、削除の取消と保存、追加後の再起動保持、削除後の再起動で非復活、ライト/ダーク、最大化、正常終了を確認。
- 実画面で7種類すべての入力操作や、終了確認の全分岐、保存失敗ダイアログ、最小サイズ・高DPIの網羅確認までは実施していない。型別保持と失敗時データ保持はUnit Testで確認。
- Stableの実設定を読み書きせず、配布物・Shell登録・ピン・実JumpListを変更していない。Stable/Dev識別と設定/IPC/Mutex隔離は既存ChannelTestsで確認。
- P2b-A source、Test.ps1、Job/Mock検証、実Shell試験、発行・インストールは実施していない。

## 今回の変更ファイル

- src/Launcher/MainWindow.xaml
- src/Launcher/MainWindow.xaml.cs
- src/Launcher/ItemEditDraft.cs
- src/Launcher/ItemEditorControl.xaml
- src/Launcher/M2Settings.cs
- scripts/Test-Channel.ps1
- tests/Launcher.Tests/ItemEditorTests.cs
- tests/Launcher.Tests/GroupManagementTests.cs
- docs/ui-item-management.md

既存のGroupController、GroupEditor、JumpListServiceのアイテムAPIと保存処理を再利用し、これらの開始時点のソースには今回の変更を加えていない。

## 差分と残課題

review.diffは実indexと独立した一時indexで開始時点・完了時点をtree化し、その間の差分を生成する。既存のFluent・グループ管理・チャンネル・P2b-Aの差分を含めない。git diff --checkと、開始treeを入れた別indexへのgit apply --cached --check / apply後のtree一致を検証する。内容は表示・読解せず、サイズのみ報告する。

実Shellのピン分離、表示、Next/Previous、登録解除後のStable保護は未確認。別途明示承認された環境で確認する。並べ替え、グループ間移動、アイコン選択改善は追加していない。
