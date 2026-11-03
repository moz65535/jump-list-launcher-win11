# JumpListナビゲーションアイコン

2026-10-24。B「ブランドパネル」を採用。Previousは左、Nextは右。
Stableは#63B3FF、Devは#FFB15B。既存本体アイコンのデザイン・資産は変更しない。

## 資産

正本はassets/branding/navigation/nav-{stable|dev}-{prev|next}.svgの4件。
デザイン工程のnav-*-b.svgから内容を変えずに採用した。PNGは各16/20/24/32/40/48/64/128/256px、ICOは同9サイズのPNGフレーム方式。A案は比較成果物に保持し、製品側では使用しない。

生成はscripts/Generate-NavigationIcons.pyとRender-NavigationIcons.cjs。PillowとNode/sharpを使い、SVGを各サイズの4倍で描画してLanczos3で縮小する。PreviousのSVG反転は縮小後に損失なく適用する。16px画像を大サイズへ拡大しない。
既存生成物を上書きしないため、再生成時は新しい出力先を指定する。

```powershell
python scripts/Generate-NavigationIcons.py --output C:\absolute\new-navigation-assets
```

--nodeと--node-modulesでローカルのNode/sharpを指定できる。自動インストール・ダウンロードはしない。既存生成物がある通常ビルドではPython/Nodeによる再生成は行わない。
資産のSHA256はnavigation/SHA256SUMS.txt、ツール版はtool-versions.jsonに記録する。

## Native格納

src/NavIcons/NavIcons.vcxprojが、既存LauncherChannelに従い次のresource-only DLLを作る。

| チャンネル | DLL |
|---|---|
| Stable | JumpListLauncher.NavIcons.Stable.dll |
| Dev | JumpListLauncher.NavIcons.Dev.dll |

エントリポイントなし、コード・CRT依存・COM登録・新IPCなし。
helperの既存0番を変えないため、JumpCommand.exeにリソースを追加する方式は採用しない。

| 操作 | .rcのID | JumpTaskの0始まりインデックス |
|---|---:|---:|
| Previous | 101 | 0 |
| Next | 102 | 1 |

IDとインデックスは別物。隔離生成物のRT_GROUP_ICON列挙順とExtractIconEx(index=0/1)の結果を、元ICOと照合済み。将来のリソース変更時にも対応を再検証する。

## ビルド・配布

Build-Native.ps1は従来helperに続いてNavIconsプロジェクトをビルドする。IncludeTestsの意味・既存Native出力規則・チャンネル指定は維持。
Launcher.csprojの既存Content配置方式で、チャンネルに対応するDLLをbuild/publishのアプリ横へコピーする。既存Publish-Channel.ps1の配布処理は変更しない。
SkipNativeBuildを使う場合は、先に同チャンネル・同ConfigurationのhelperとNavIconsをビルドしておく。DLLを生成しないままの正式配布は認めない。

## JumpTaskと欠落時の挙動

SampleJumpTasksは、検証済みhelper絶対パスの親からDLLの絶対パスを組み立てる。チャンネルはコンパイルされたAppIdentity.Channelを使う。作業ディレクトリやDebug/Releaseから推測しない。
ApplicationPath、--prev/--next、表示名・順序・WorkingDirectoryは維持し、2つのナビゲーションtaskのIconResourcePath/Indexだけを専用参照へ変更する。

DLLがない場合は起動処理を失敗させず、従来のhelper,0へ戻す。Appの既存IpcLogへ欠落パスとfallbackを記録する。ログcallbackを渡さない利用ではTrace warningを使う。
通常アイテムのAuto fallbackはM2JumpTasksAdapterの従来処理のままで、helper,0を参照する。実行先のfallbackを新設したわけではない。

ShellJumpListのInvalidItem時の再試行は変更しない。アイコンを外して成功した場合を、専用アイコン表示成功とは扱わない。
既存ログのJumpList committedだけで実Shell表示の成功を判定しない。P-15のログ改善は本変更に含めない。

## 検証境界

両Releaseチャンネルを隔離ビルド・隔離publishし、Nativeリソースと本体アイコンを静的抽出した。関連する純粋なJumpTask生成・識別子テストを各8件実行。Launcher/helperの実起動、実Shell、登録、ピン、Start Menuへの反映は行っていない。
P2b-AのBuild ContractはMock fixtureを固定cscで作る別契約。契約JSON、Manifest、Job/Mockコード、scripts/Test.ps1は変更・実行していない。凍結されたSourceDigest/Manifestを製品変更に合わせて更新する作業も行わない。
運用への配布と通常Windows実Shell検証は別途承認後の工程。
