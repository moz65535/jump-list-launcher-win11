# Launcher.Avalonia

Avalonia と ShellChecks は、nuget.org で公開された `ShellInterop.Core` と `ShellInterop.JumpList` （それぞれ `0.2.0-preview.2` と `0.2.0-preview.5`）を PackageReference で参照します。ShellInterop の隣接ソースは不要で、
通常の `dotnet restore` / `dotnet build` で取得・ビルドできます。
廃止済み: `ShellInteropSourceRoot` の指定と、隣接する `windows-shell-core-public-candidate` の探索・ProjectReference。
.NET 10 SDK を使い、各プロジェクトのディレクトリで `dotnet --version` が 10.0 系を返すことを確認します。
PowerShell スクリプトは PowerShell 7（`pwsh`）で実行します。

ローカルの Directory.Build.props / targets は、WPF 版のチャネル設定や出力先・ネイティブヘルパーのターゲットを継承しないためのものです。

## 現行 APP-30 の設計方針

[設計判断](../../docs/DESIGN-DECISIONS.md) に従い、製品と VM の実環境検証には同じ General を使用します。DevelopmentVm、GeneralShellTest、独自 Setup と専用 SetupChecks は APP-30-BUILD-MODE-CLEANUP01 で撤去しました。

General の正式インストーラーには Inno Setup 7.1.1 を採用しました（DEC-009）。生成方法は [Inno Setup ビルド手順](../../installer/inno/README.md) を参照してください。結果不明時の通常編集・設定保存の設計方針は別工程で確認します（DEC-005）。

## General のインストール・更新・削除

一般ユーザー向けの正式配布は Inno Setup EXE のみです（DEC-012）。ビルド済み ZIP は開発・内部検証用です。ポータブル版や ZIP 展開のみでの利用は正式サポート対象外です。GitHub の自動生成ソースアーカイブには製品バイナリは含まれません。[ユーザーガイド](../../docs/USER-GUIDE.md) を参照してください。

| 項目 | 仕様 |
|---|---|
| 製品名／Publisher | JumpList Launcher Avalonia ／ Moz |
| Inno Setup AppId | `{A762261D-1DCA-4BB5-B481-0249DB892456}` |
| AUMID | `Moz.JumpListLauncher.Avalonia.General` |
| 正式配備先 | `%LOCALAPPDATA%\Programs\JumpListLauncher.Avalonia.General\app`（固定） |
| 製品データ | `%LOCALAPPDATA%\JumpListLauncher.Avalonia.General` |
| 正式ショートカット | 現ユーザーのスタートメニュー Programs に `JumpList Launcher Avalonia.lnk` を作成 |
| 起動 | `Launcher.Avalonia.exe`、引数なし、作業ディレクトリは EXE の親 |
| 対象とインストール範囲 | Windows 11 x64、per-user、非昇格、日本語のインストール・アンインストール UI |
| 製品形式とランタイム | .NET 10 Framework-dependent、`Microsoft.NETCore.App` 10.x x64 が必要 |

**更新:** Launcher を正常終了し、同一 AppId のセットアップで上書き更新します。設定・登録アイテム等は保持します。同一製品系列では AppId、AUMID、正式配備先を維持します。更新後に JumpList が消失した場合は、アプリの「明示反映」で再発行できます。

**通常・サイレントアンインストール:** 製品ファイル、正式 LNK、アンインストール登録を削除し、製品データを保持します。削除オプションは既定で OFF です。再インストール時に保存済みの設定と登録アイテムを再利用できます。

**完全アンインストール:** Launcher の正常終了を前提とし、削除オプションを明示的に ON にしたうえで標準の削除確認にも同意した場合に限り、製品専用データ領域を削除します。Inno Setup 標準の `DelTree` と必要最小限のパス確認を使い、再解析ポイント経由の領域外削除を防ぎます。登録アイテムのリンク先実体、他アプリ・他構成・他ユーザーのデータ、Windows 共通設定・共通キャッシュは削除対象外です。意図的な並行プロセスによるパス置換競合への完全耐性は要件外です。

**キャンセル・削除失敗:** 確認までにキャンセルした場合は削除を始めず、チェック状態は次回に引き継ぎません。製品データの削除に失敗した場合は残存の可能性を通知し、通常の製品削除は可能な限り完了させます。残存警告の後に表示される標準の完了メッセージは、製品の標準管理資産の削除完了を示します。

## ビルドモード（APP-14E-03）

`dotnet build src/Launcher.Avalonia/Launcher.Avalonia.csproj -c Debug` は既定の `Disabled` ビルドです。実 Shell 操作は無効です。Debug／Release と次のモード指定は独立しています。

- `-p:LauncherShellMode=General` は一般配布向けです。Shell 操作は非昇格の対話セッションで、現在のユーザー・セッション、General の AUMID `Moz.JumpListLauncher.Avalonia.General`、保存済み設定を確認して実行します。削除は有効な成功履歴と明示確認が必要です。自動同期は毎起動 OFF です。Launcher 未起動時の JumpList `--next` / `--previous` は、そのプロセスが単発 Owner となり、ウィンドウを出さずにセット（複数カテゴリ）またはグループを移動・保存し、自動同期の設定に関係なく明示的に Shell 更新して終了します（失敗時は終了コード 1 と `run-item-errors.log`）。
- `-p:LauncherShellMode=UiReview` は画面確認用です。発行・測定は Fake 経路を使い、General とプロファイル・mutex・IPC を分離します。

アプリは EXE の配置場所や正式ショートカットの有無・属性を Shell 操作の許可条件に含めません。JumpList の項目には実行中の Launcher EXE を起動先として設定します。

General は旧 Setup の `owner.json` と `operation.lock` による所有確認を行わず、旧 `deployment.json` が残っていても Shell 操作を拒否しません。設定保存と Shell 操作にはユーザー単位の Mutex を使い、設定保存前に改訂を照合します。Shell 操作が未実行、または状態不変と確認できた失敗では、その操作の journal を終了して再試行できます。結果が不明な場合や Publisher の停止を確認できない場合は `shell/shell-operation.json` を保持し、Shell 変更と設定保存を停止します。GUI 起動と設定読み込みは可能です。設定保存が一時的な競合で保留された場合は編集内容を画面に保持し、「設定の保存を再試行」から保存できます。

削除には同じユーザーと AUMID での発行成功履歴 `shell/last-publication.json` と明示確認が必要です。旧 Setup の owner の履歴は参照しないため、この版で発行が成功してから削除できます。

Avalonia の中間・最終出力は `obj/<モード>/` と `bin/<モード>/` に分かれます。ShellChecks は General を既定かつ唯一の対応モードとします。

General では Launcher 自身のデバッグシンボル生成と、NuGet 依存からの PDB ファイルのコピーを引き続き抑止します。発行物に不要な PDB、自プロジェクトの不要なローカル絶対パス、認証情報・秘密情報、開発環境固有の設定、VM 承認情報、不要なログ・試験データ・検証専用資産が含まれていないことを確認します。旧 0.2.0-preview.1 向けの ShellInterop.Core / ShellInterop.JumpList の個別例外は廃止済みです。

正規の依存ライブラリや .NET AppHost に元から含まれる CodeView（RSDS）などのデバッグ参照情報は、正規の上流資産との対応と整合性を確認し、今回の開発環境の情報が混入せず、機密情報・個人情報等に懸念がない場合に限り許容します。参照先が絶対パスであることだけでは不合格としません。

発行物の由来・整合性・再現性を優先し、デバッグ参照情報の除去のみを目的とした上流 DLL・AppHost の直接改変、上流パッケージの独自再ビルド、依存パッケージの変更、製品の再発行は行いません。

## 過去の開発記録（廃止済み専用 VM）

以下の APP-10C・APP-11 と専用 VM 設定は当時の記録です。

### VM Shell ゲート（APP-10C）

通常起動では Shell 更新・削除・自動同期は無効。`--shell-vm` で起動し「安全条件を確認」を押すと、VM ゲート、所有者、ジャーナルを読み取りで確認する。確認では Shell を変更しない。更新と削除は別の明示操作で、各操作の直前に安全条件を再確認する。アプリ終了時に JumpList を削除しない。更新対象はナビゲーション3タスクと選択グループのアイテム。

### APP-11: 明示的な自動同期

自動同期は起動時 OFF で、設定に保存しない。安全条件 PASS 後に「自動同期を開始」を押すと、現在のグループをまず更新し、Publisher の正常終了とジャーナル解消まで成功した場合のみ ON になる。GUI 選択および稼働中インスタンスへの Previous / Next IPC は同じ選択変更経路で同期する。処理中の変更は最後の選択へまとめ、操作を同時実行しない。各更新でゲートを再評価し、失敗・不明状態では BLOCKED として自動再試行しない。「停止」は実行中の処理を安全に完了させ、後続の同期を破棄する。削除確定時も先に停止し、処理完了を待ってから削除する。削除キャンセルは同期状態を変更しない。

単発更新は自動同期を有効にしない。通常モードや新規起動時の Previous / Next が自動同期を有効にすることはない。既存インスタンスがない Previous / Next は従来どおり処理できず終了する。実 VM での自動同期検証は別工程で行う。

### 専用 VM ビルドのローカル設定

実 Shell 検証用のビルドに限り、プロジェクトと同じディレクトリに Git 除外済みの `VmGate.local.json` を作ります。以下のプレースホルダーを、専用 VM の ID（ハイフン区切りの GUID）と、ゲストのローカル対話ユーザー名（マシン名やドメインの接頭辞なし）に置き換えます。

```json
{
  "VmId": "<専用VMのGUID>",
  "UserName": "<ゲストのローカルユーザー名>"
}
```

DevelopmentVm のビルド／publish 時に値が `Launcher.Avalonia.dll` のリソースへ埋め込まれます。成果物は専用 VM での検証にのみ使います。設定ファイルを配備先に置いたり、既存の承認 JSON を編集したりしても、ビルド時に埋め込んだ値は変わりません。設定が不正・不完全なら実 Shell 操作は拒否されます。Disabled と General のビルドはローカル設定ファイルの有無にかかわらず利用できます。

ホストで `Get-VM -Id '<専用VMのGUID>'` を確認し、事前に確認した専用 VM の名前と Running を照合します。対象の同一性・AUMID 衝突なし・操作対象・復旧方法は人が確認します。承認情報の作成・転送とゲスト側の実確認は APP-06 の手順に従います。

配置フォルダーの `avalonia-vm-approval.json` は次のプロパティを持つ：`VmId`, `HostVerifiedRunning`, `CollisionChecked`, `RecoveryChecked`, `Machine`, `UserSid`, `Session`, `AppId`, `Executable`, `Shortcut`, `DataDirectory`。三つの確認値は確認後のみ true。`AppId` は `Moz.JumpListLauncher.Avalonia.App02`。SID・セッション・マシン・実行 EXE・デスクトップの `JumpListLauncher.Avalonia.App02.Isolated.lnk`・`%LOCALAPPDATA%\JumpListLauncher.Avalonia.ShellVm` は実環境の値と正確に一致させる。EXE は `Launcher.Avalonia.exe`。承認情報に加え、Windows の対話ユーザー名とビルド時の `UserName` の一致、承認 JSON の `VmId` とビルド時の `VmId` の一致、Hyper-V 機種表示、プロセス AUMID、ショートカットの AUMID・対象・空の引数、未解決ジャーナル不在を確認する。

JSON は操作ミスを抑えるための人の申告であり、ホストの Get-VM 結果をゲストが暗号学的に検証するものではない。編集できる管理者は偽装できる。AUMID の衝突なし、承認した正しい VM と復旧可能性は人の確認が必要。実機や他 VM で承認 JSON を用意してはならない。

## APP-08: JumpList とアイテム起動

選択グループのアイテムは表示順に、ナビゲーション3件の後ろへ追加する。登録可否と実際の表示件数は Windows Shell が決める。実際の Explorer の表示やクリックは VM 上で別途確認する。

タスクは対象 EXE を直接埋め込まず、`--run-item <32桁のID>` でこのアプリを起動する。既存インスタンスがある場合は同一ユーザー・セッションの IPC へ通知する。どちらの場合も保存済み設定から ID を一意に解決し、ItemLauncher が EXE を起動する。終了中の失敗は専用設定フォルダーの `run-item-errors.log` に記録する。古い項目、設定破損、ID 重複などは起動を拒否する。通常起動では Shell 更新を行わない。

入力欄では引用符付き EXE と引数を明確に区別できる場合のみ保存時に分離する。引数欄が入力済みの場合は上書きしない。参照ボタンは EXE を選択し、引数を変更しない。

## APP-12: グループ内の並べ替え

アイテムを選び「上へ」「下へ」で隣接する項目と入れ替える。移動後も同じ項目を選択し、既存の `Order` を現在のグループ内だけで付け直して保存する。General で一時的な競合により保存が保留された場合は、新しい順序を画面に保持し、競合解消後に再保存できます。保存を続けられない異常では順序を戻し、編集・保存を停止します。JumpListではナビゲーション3項目の後に保存順でアイテムを並べる。自動同期がOFFならShellに書き込まず、ONなら保存成功後に既存の安全な同期経路で反映する。実Explorerの表示順はVMで別途確認する。


## APP-13: 区切り線

アイテム一覧で「区切り線を追加」を押すと、選択行の直後（未選択なら末尾）に追加する。区切り線は選択して「上へ」「下へ」で移動でき、「削除」で1件削除する。編集・実行はできない。通常アイテムと同じ順序で保存され、再読込後も復元される。旧設定のKind未指定は通常アイテムとして読み込む。不明なKindは読み込みを拒否する。

自動同期OFFでは変更を保存するだけで、ONでは保存成功後に既存の安全ゲートと同期経路を使う。Windowsは先頭・末尾や連続する区切り線の一部を表示しない場合があるが、保存内容は削除しない。今回のAvalonia側の区切り線反映は実Shell未検証で、専用VMでの確認は次工程。

## 過去の開発記録（独自 Setup 同梱の検証用 ZIP）

以下は旧 Setup 同梱候補の記録です。現行 General の発行手順は APP-30-GENERAL-PACKAGE02 を参照してください。

PowerShell 7（`pwsh`）と .NET 10 SDK を使用します。ShellInterop のソースは不要で、パッケージは nuget.org から復元されます。Launcher の現在のソースを、元の作業ツリーと別の領域にコピーします（.git、bin、obj、artifacts、VmGate.local.json は除外）。

Build-GeneralZip.ps1 に、ソースコピーの外にある新規 `-OutputDirectory` と、次の原文を指定ファイル名で置いた `-NoticesDirectory` を渡します。スクリプトは通知の SHA-256 を確認し、x64 / Framework-dependent / Release で publish した成果物と、復元済みパッケージのライセンスおよび JumpList の XML ドキュメントを ZIP に収録します。

- Avalonia-MIT.txt: https://raw.githubusercontent.com/AvaloniaUI/Avalonia/2d79ba55fae1b1e71c69f93a668080c9029e6a31/licence.md
- MicroCom-MIT.txt: https://raw.githubusercontent.com/kekekeks/MicroCom/76785efcafd91b5902fd19dd11145f6dd655b7b4/LICENSE
- Tmds-DBus-MIT.txt: https://raw.githubusercontent.com/tmds/Tmds.DBus/b4a7fed0b878f74cb54f7cca84d2889af4e596ba/COPYING

SetupChecks は候補 ZIP を引数に取り、隔離フォルダーと Fake リンクだけでセットアップ経路を確認します。実機のショートカットや設定を使いません。
