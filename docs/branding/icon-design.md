# JumpList Launcher：オリジナルアイコン設計

制作日：2026-10-23。今回新規作成した幾何学SVGを正本とする資産セット。アプリ本体、publish、配布物、ショートカット、Shell登録には組み込んでいない。

## 調査範囲と統合境界

開始時点：master / 745376bacc4c79f62d9f02c597e033143b894e85。既存dirty/untrackedを保持。

追跡/未追跡のソース内に正式なSVG/PNG/ICO資産は見つからなかった。Launcher.csprojにApplicationIcon指定、MainWindowにWindow.Icon指定はなく、Nativeにアイコン用.rc/ResourceCompileはない。READMEに正式なブランド規約もない。現在のショートカットは対象EXEのリソース番号0を指定する。JumpTaskの起動対象アイコンは別用途であり、今回置き換えない。インストーラーは未実装。

今回追加するのはassets/branding、docs/branding/icon-design.md、scripts/Generate-Branding.pyのみ。既存ファイル、Stable/Dev識別、UI、P2b-A、publish、実設定、登録を変更しない。アプリのビルド・実起動・Shell操作も行わない。

## 3候補

| 候補 | コンセプト | 意図・小サイズ方針 |
|---|---|---|
| A / リスト・ゲート（a-lanes） | 3行の中央行が、そのまま右向きの起動矢印になる | 「選んだ行から起動」を一体形で表現。中央の連続した面と上下の短いリスト線を離して、16pxでも3段を維持する |
| B / 選択レール（b-chevron） | 3本のリスト線と独立した右向きシェブロン | 中央行を色で強調し、右の開いた矢印を起動操作として分離。左右の隙間を確保する |
| C / 段差スタック（c-stack） | 太い3段の項目と、下段から伸びる起動矢印 | 整理された項目の積層を表現。線より太い帯を使う。下側の重心はA/Bより強い |

各案は角丸のニュートラルパネルを共通骨格に持つ。四分割、リング、多色装飾、文字ロゴを使わない。候補はすべて残す。

## 色・形

- パネル：#202B3A。明暗背景の両方で前景を安定させるニュートラル色。
- 細い外周：#8C9BAF。暗い背景でもパネルの境界を補助する。
- リストの基準色：#F3F6FA。
- Stableのアクセント：#63B3FF（落ち着いた青）。
- Devのアクセント：#FFB15B（青と離れたオレンジ）。

Stable/Devはアクセント色以外が完全一致。XMLを色正規化して一致を検証する。形状差・DEVバッジは追加していない。64単位viewBox、4単位の外側余白、5～8単位の主要な帯/線で構成。16px時の主要線は概ね1.25～2px相当。背景は透明で、角丸パネルだけが描画される。

## 推奨：A / リスト・ゲート

リストの中央行と起動矢印が一体になり、少ない図形で用途が伝わるためAを推奨する。Bより右矢印の面が連続して小サイズでまとまり、Cより重心が中央にある。青/オレンジのアクセント面積が十分あり、同じ製品の2チャンネルと認識しやすい。

## 出自と権利方針

最終SVG、PNG、ICOはすべて今回新規作成した。SVGのrect/pathと座標はこの作業で直接記述した。既存ロゴ・既存SVG・ダウンロード画像・素材サイト・アイコンフォント・画像生成AIの出力を参照/トレース/流用していない。ShareX、PowerToys、Windows/Microsoftの標章やOS標準アイコンを制作参照にしていない。

SVGはsvg/rect/pathのみ。外部参照、image、text、use、script、フィルター、外部フォント、不要なメタデータはない。生成処理も外部通信を行わない。説明できる出自は、このSVGの直接記述とローカル変換の工程にある。既存商用ブランドの調査や商標登録の判定を行ったという意味ではない。

比較シートの説明ラベルだけはローカルのYu Gothicを使用する。フォントファイルは配布しない。アイコン本体はフォント非依存。

## ファイル構成

- assets/branding/candidates/icon-{stable|dev}-{a-lanes|b-chevron|c-stack}.svg：6正本。
- 同名に-{16|32|64|256|1024}.pngを付けた透過プレビュー：30枚。
- assets/branding/final/icon-stable.svg、icon-dev.svg：推奨Aのコピー。
- assets/branding/final/icon-{stable|dev}-{16|20|24|32|40|48|64|128|256|1024}.png：20枚。
- assets/branding/final/icon-stable.ico、icon-dev.ico：それぞれ16/20/24/32/40/48/64/128/256の9フレーム。
- assets/branding/preview-sheet.png：全3候補、両チャンネル、明暗背景、16/32/64の実サイズと16の4倍nearest拡大を並べた比較表。
- assets/branding/tool-versions.json：使用したローカル変換ライブラリの版。
- assets/branding/SHA256SUMS.txt：資産、説明文書、生成スクリプトのSHA256と正確なファイル一覧。自己参照を避けるため、このmanifest自体は含めない。
- scripts/Generate-Branding.py：SVGを読み込んでPNG/ICO/比較表/manifestを再生成するスクリプト。SVGのデザインは書き換えない。
- docs/branding/icon-design.md：この文書。

## 生成方法とローカルツール

Python / Pillow 12.3.0とNode.js / sharp 0.35.5を使用。sharp内のlibrsvg 2.63.2 / libvips 8.18.7でSVGを各出力サイズの4倍にラスタライズし、Lanczos3で縮小する。PNGはRGBA透過。ICOは正確な各サイズのPNGを9フレームのICOディレクトリに格納する。Windows 11向けのPNGフレーム方式を使用し、旧OS向けDIB方式にはしていない。

クローンのルートで、Pillow を利用できる Python と sharp を利用できる Node.js を使います。アプリアイコンの生成は `python scripts/Generate-Branding.py` を使用します。必要に応じて `--node`、`--node-modules`、`--font` を指定できます。

ナビゲーションアイコンは PowerShell 7 で次のように生成します。`--node-modules` に `sharp` フォルダーを直接含む既存ディレクトリを指定します。通常は PATH 上の `node` を使用し、別の Node.js を使う場合は `--node` に実行ファイルを指定します。

```powershell
python scripts/Generate-NavigationIcons.py --node-modules '<sharp を含む node_modules のパス>' --output 'artifacts/navigation-preview'
```

`--output` は未作成のディレクトリを指定してください。依存パッケージは事前に利用可能にしておきます。スクリプトによる自動インストールやダウンロードはありません。

文書だけ変更した後のハッシュ再生成は `python scripts/Generate-Branding.py --manifest-only`。同じツールチェーンでは再生成ファイルのハッシュ一致も確認する。

## 検証

検証済みの結果：

- 6 SVGはsvg/rect/pathのみ、外部参照なし。Stable/Devはアクセント色の正規化後に完全一致。
- 50 PNGすべて寸法・RGBA・透明余白の確認PASS。
- 両ICOの全9サイズをPillowでデコードし、各元PNGとの全ピクセル一致PASS。
- WindowsのWPF IconBitmapDecoderでも両ICOを読込成功。それぞれ16/20/24/32/40/48/64/128/256の9フレームを認識。
- 同一ツールチェーンで全生成を2回実行し、当時の64件のmanifestハッシュが完全一致。文書の結果追記とスクリプトの未使用import整理後、manifestを更新。
- 明暗背景の比較シート、実サイズ16/32/64と16px拡大、推奨256pxを目視確認。Aでは16pxでも上下行と中央矢印が分離し、32pxでは矢印の面が明瞭。256/1024はSVGからのラスタライズで、元が低解像度の画像を拡大していない。
- 本体への組み込みをしていないため、EXEリソース抽出・実タスクバー・実ショートカットのアイコン更新はNOT RUN。アプリのビルド・テストも今回の検証対象外。

## 後続統合時に使う資産

- WPFのEXE用：チャンネルに応じてfinal/icon-stable.icoまたはicon-dev.icoをApplicationIconへ指定する。Window.IconのWPFリソース指定も必要に応じて追加し、ビルド時のチャンネル条件を揃える。
- Native用：採用する場合のみ、専用の.rc/ICONリソースを最小限で追加する。JumpCommandのタスク用アイコンを変更するかは別途判断する。
- ショートカット：現在の指定はEXE,0。埋め込み後のEXEに一致することを確認し、既存ピンのキャッシュ問題は実Shell試験として扱う。AUMIDや登録方式は変えない。
- README/説明資料：256/1024 PNGまたはSVG。インストーラーは方式未決定のため、採用方式に応じてICO/PNGを選ぶ。

アイコンを含むEXEへの更新、再発行、実登録、ピンの作り直しは今回行わない。既存Stable/Devの実利用環境を上書きしない。


## 今回分のreview.diff

既存のリポジトリルートreview.diffは上書きしない。今回分は成果物フォルダー内のbranding/review.diffに保存する。開始時点の全追跡/未追跡ファイルを独立一時indexでtree化し、今回の3パスだけを加えた完了treeとの差分をgit diff --binary --full-indexで生成する。実indexは変更しない。diff --checkと、別の一時indexへのapply --cached --check / apply後のtree一致を確認する。既存UI・チャンネル・P2b-A等の差分は含めない。

## Avalonia General の製品アイコン（2026-12-09、APP-31-ICON-HOTFIX01）

上記の Stable／Dev の配色判断は WPF 当時の履歴として保持する。Avalonia 版 General の正式製品アイコンは、旧 Stable の正本 `assets/branding/final/icon-stable.ico`（採用デザインＡ、アクセント #63B3FF）に統一する。Dev の橙は Avalonia General では使用しない。

- EXE の `ApplicationIcon`、Setup／アンインストーラーの `SetupIconFile`、全ウィンドウの既定アイコンは `icon-stable.ico` を参照する。Start Menu ショートカットとアプリ一覧の `UninstallDisplayIcon` は製品 EXE のアイコンを使う。
- About の画像は同じデザインの `icon-stable-128.png` を使う。
- 資産の複製や再生成はしない。ユーザーが登録した項目のアイコンと Windows 標準アイコンは対象外。
