# Launcher.Avalonia

開発時は、このリポジトリと `windows-shell-core-public-candidate` を同じ親ディレクトリに配置します。Core と新しい ShellInterop.JumpList の両方を参照します。ProjectReference は開発用の相対参照であり、配布方式ではありません。

ローカルの Directory.Build.props / targets は、WPF 版のチャネル設定や出力先・ネイティブヘルパーのターゲットを継承しないためのものです。

## ビルドモード（APP-14E-03）

`dotnet build src/Launcher.Avalonia/Launcher.Avalonia.csproj -c Debug` は既定の `Disabled` ビルドです。実 Shell 操作は無効です。Debug／Release と次のモード指定は独立しています。

- `-p:LauncherShellMode=DevelopmentVm` は承認済みの専用 VM 用です。既存の `VmGate.local.json` をビルド時に必要とします。実 Shell 操作には `--shell-vm` 起動と GATE1 の通過が必要です。
- `-p:LauncherShellMode=General` は一般配布向けです。非昇格の対話セッションで、正式配置・専用リンク・現在ユーザー・設定と owner の照合、操作ロック取得、未解決 journal がないことを確認してから操作します。AUMID は `Moz.JumpListLauncher.Avalonia.General`。削除は有効な成功履歴と明示確認が必要です。自動同期は毎起動 OFF です。
- `-p:LauncherShellMode=GeneralShellTest` は使い捨て Windows の限定試験専用です。実操作の候補にするにはビルド時に `-p:GeneralShellTestGuestSid=<専用標準ユーザーの SID>` と `-p:GeneralShellTestGuestSessionId=<実測した対話 SessionId>` を指定します。SessionId は先頭ゼロのない正の Int32 が必須です。SID 未指定時と、SID または SessionId が実行環境と一致しない場合は実操作を拒否します。ゲストの正式配置、専用リンク、設定、owner と、owner と同じディレクトリに事前作成した通常ファイル `operation.lock` が必要です。Shell 更新は明示操作だけです。削除・再表示・自動同期は無効です。

General の専用リンク仕様は、現在のユーザーの Programs フォルダーにある `JumpList Launcher Avalonia.lnk`、上記 AUMID、現在の Launcher EXE、空の引数、EXE の親ディレクトリを作業ディレクトリとする構成です。アプリはリンクを読み取りで照合します。正式 EXE は `%LOCALAPPDATA%\Programs\JumpListLauncher.Avalonia.General\app\Launcher.Avalonia.exe`。通常 General は事前作成された `shell/operation.lock` と、そのファイル・親ディレクトリの実体を記録した version 2 の owner を必要とします。セットアップ手順は `../Launcher.Avalonia.Setup/SETUP.txt` を参照してください。旧 owner の自動移行や未解決 journal の自動削除は行いません。ZIP 更新時は全セッションでアプリを終了してください。

Avalonia の中間・最終出力は `obj/<モード>/` と `bin/<モード>/` に分かれます。General の ShellInterop 参照はデバッグシンボルなしで専用構成にビルドします。ShellChecks の既定は DevelopmentVm の Fake 回帰です。General の確認には ShellChecks のビルドにも `-p:LauncherShellMode=General` を指定します。

## VM Shell ゲート（APP-10C）

通常起動では Shell 更新・削除・自動同期は無効。`--shell-vm` で起動し「安全条件を確認」を押すと、VM ゲート、所有者、ジャーナルを読み取りで確認する。確認では Shell を変更しない。更新と削除は別の明示操作で、各操作の直前に安全条件を再確認する。アプリ終了時に JumpList を削除しない。更新対象はナビゲーション3タスクと選択グループのアイテム。

## APP-11: 明示的な自動同期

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

選択グループのアイテムは表示順に、ナビゲーション3件の後ろへ追加する。JumpList のローカル上限100件に合わせてアイテムは先頭97件まで。実際の Explorer の表示やクリックは VM 上で別途確認する。

タスクは対象 EXE を直接埋め込まず、`--run-item <32桁のID>` でこのアプリを起動する。既存インスタンスがある場合は同一ユーザー・セッションの IPC へ通知する。どちらの場合も保存済み設定から ID を一意に解決し、ItemLauncher が EXE を起動する。終了中の失敗は専用設定フォルダーの `run-item-errors.log` に記録する。古い項目、設定破損、ID 重複などは起動を拒否する。通常起動では Shell 更新を行わない。

入力欄では引用符付き EXE と引数を明確に区別できる場合のみ保存時に分離する。引数欄が入力済みの場合は上書きしない。参照ボタンは EXE を選択し、引数を変更しない。

## APP-12: グループ内の並べ替え

アイテムを選び「上へ」「下へ」で隣接する項目と入れ替える。移動後も同じ項目を選択し、既存の `Order` を現在のグループ内だけで付け直して保存する。保存に失敗した場合は順序を戻し、編集・保存を停止する。JumpListではナビゲーション3項目の後に保存順でアイテムを並べる。自動同期がOFFならShellに書き込まず、ONなら保存成功後に既存の安全な同期経路で反映する。実Explorerの表示順はVMで別途確認する。


## APP-13: 区切り線

アイテム一覧で「区切り線を追加」を押すと、選択行の直後（未選択なら末尾）に追加する。区切り線は選択して「上へ」「下へ」で移動でき、「削除」で1件削除する。編集・実行はできない。通常アイテムと同じ順序で保存され、再読込後も復元される。旧設定のKind未指定は通常アイテムとして読み込む。不明なKindは読み込みを拒否する。

自動同期OFFでは変更を保存するだけで、ONでは保存成功後に既存の安全ゲートと同期経路を使う。Windowsは先頭・末尾や連続する区切り線の一部を表示しない場合があるが、保存内容は削除しない。今回のAvalonia側の区切り線反映は実Shell未検証で、専用VMでの確認は次工程。

### General の検証用 ZIP

Windows PowerShell ではなく PowerShell 7 を使用します。Launcher の現在のソースを、元の作業ツリーと別の領域にコピーします（.git、bin、obj、artifacts、VmGate.local.json は除外）。同じ階層の windows-shell-core-public-candidate フォルダーへ、ShellInterop の f6ab27ac758338c5a6d33fed81a623df6f723dca を git archive --format=zip で採取して展開します。作業中の ShellInterop HEAD は使いません。

Build-GeneralZip.ps1 に、両ソースの外にある新規 -OutputDirectory、展開元の -DependencyArchive、次の原文を指定ファイル名で置いた -NoticesDirectory を渡します。スクリプトは固定依存と通知の SHA-256 を確認し、x64 / Framework-dependent / Release で publish した内容だけを ZIP に入れます。

- Avalonia-MIT.txt: https://raw.githubusercontent.com/AvaloniaUI/Avalonia/2d79ba55fae1b1e71c69f93a668080c9029e6a31/licence.md
- MicroCom-MIT.txt: https://raw.githubusercontent.com/kekekeks/MicroCom/76785efcafd91b5902fd19dd11145f6dd655b7b4/LICENSE
- Tmds-DBus-MIT.txt: https://raw.githubusercontent.com/tmds/Tmds.DBus/b4a7fed0b878f74cb54f7cca84d2889af4e596ba/COPYING

SetupChecks は候補 ZIP を引数に取り、隔離フォルダーと Fake リンクだけでセットアップ経路を確認します。実機のショートカットや設定を使いません。
