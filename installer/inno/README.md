# General インストーラーのビルド

[公式ダウンロード](https://jrsoftware.org/inno-setup/downloads)から入手した Inno Setup 7.1.1 の `ISCC.exe` を PowerShell 7 から使用します。入力は General の Release / win-x64 / .NET 10 Framework-dependent の発行物一式です。製品の識別子・必要ランタイム・更新と削除の仕様は [Launcher.Avalonia README](../../src/Launcher.Avalonia/README.md) を参照してください。

この EXE が一般ユーザー向けの唯一の正式配布物です（[DEC-012](../../docs/DESIGN-DECISIONS.md#dec-012-general-の正式配布経路をインストーラーに統一)）。ビルド済み ZIP は開発・内部検証用です。

## 発行

リポジトリのルートから、隔離した作業領域の payload へ発行します。

~~~powershell
dotnet publish src/Launcher.Avalonia/Launcher.Avalonia.csproj -c Release -r win-x64 --self-contained false -o <作業領域のpayload絶対パス>
~~~

## 作業領域

リポジトリ外に空の作業領域を用意し、次の構成にします。`payload` には発行ディレクトリの中身を階層ごとコピーします。既存の発行物を使う場合は由来とチェックサムを確認します。

```text
<作業領域>/
  installer/JumpListLauncher.Avalonia.iss
  payload/Launcher.Avalonia.exe
  payload/…（その他の発行ファイル）
  output/
```

リポジトリの `installer/inno/JumpListLauncher.Avalonia.iss` を `installer/` にそのままコピーします。ISS の `..\payload\*` と `..\output` は ISS のあるディレクトリから解決されます。

## CLI ビルド

作業領域をカレントディレクトリとして実行します。次の例は前工程で成功した ISCC オプションと更新検証用のバージョン指定を組み合わせたものです。今回の採用工程では再実行していません。

```powershell
$version = '1.0.1'
& 'C:\Program Files\Inno Setup 7\ISCC.exe' --no-ide-signtools --no-signing --messages-jsonl "--define=InstallerVersion=$version" "--define=SetupIcon=<リポジトリの assets\branding\final\icon-stable.ico の絶対パス>" '.\installer\JumpListLauncher.Avalonia.iss'
if ($LASTEXITCODE -ne 0) { throw "ISCC failed (exit $LASTEXITCODE)" }

$installer = ".\output\JumpListLauncher-win-x64-$version-setup.exe"
Get-Item -LiteralPath $installer -ErrorAction Stop
Get-FileHash -LiteralPath $installer -Algorithm SHA256 -ErrorAction Stop
```

`InstallerVersion` はセットアップのバージョンです。指定省略時は ISS の既定値 `1.0.1` になります。`SetupIcon` は Setup とアンインストーラーのアイコンで、省略時はリポジトリ内の `assets/branding/final/icon-stable.ico` を相対参照します。作業領域へ ISS だけをコピーする場合は絶対パスを指定してください。更新用のビルドでも同一製品系列の AppId、AUMID、正式配備先を維持します。

## スタートメニューのショートカット名（DEC-015）

正式名は `JumpList Launcher.lnk`。1.0.0 の `JumpList Launcher Avalonia.lnk` は、更新時に ISS の `[Code]` が対象 EXE・作業フォルダー・引数で所有確認したうえで同一ディレクトリ内でリネームし、続く `[Icons]` が同じパスを更新する。他の LNK は上書き・削除せず、リネーム失敗時は旧 LNK を残す。アンインストールでは所有確認済みの旧名称 LNK のみ削除する。実機でのピン・JumpList 維持は後続 VM 検証で確認する。

## 正式配布前の確認

前工程で個人・非商用開発での利用条件を確認し、ISCC のログに `Non-commercial use only` が出力されました。正式公開・第三者への再配布は保留中です。生成インストーラーの再配布条件、アプリ本体の配布条件、依存ライブラリのライセンス原文、著作権表示・第三者通知、ネイティブ資産の通知要件、署名・公開時の扱いを別工程で確認します。
