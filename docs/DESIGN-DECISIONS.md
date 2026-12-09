# JumpList Launcher の設計判断

2026-12-02 の APP-30-DESIGN-DECISIONS01 以降、ユーザーが確定した方針を記録する。
`ACTIVE` は適用中の設計判断。`RETIRED_PENDING_REMOVAL` は廃止決定済みでコード撤去待ちを示す。 `RETIRED` はコード撤去済み、`SUPERSEDED` は後継判断に置き換え済みを示す。

## DEC-001 独自 Setup の廃止

状態 **RETIRED**（APP-30-BUILD-MODE-CLEANUP01）

- 独自 Setup は正式な配布方式として使用しない。Setup と専用 SetupChecks は撤去対象とする。
- 独自の install／update／restore の追加開発は禁止する。残存コードは現行仕様として扱わない。
- 廃止済み Setup との整合性確保を目的とする製品側の追加実装も行わない。
- Advanced Installer Freeware Simple MSI は旧 General で採用され、検証実績がある。現行 APP-30 のインストーラー採用方針は DEC-009 を参照。

## DEC-002 DevelopmentVm の廃止

状態 **RETIRED**（APP-30-BUILD-MODE-CLEANUP01）

- VM 専用ビルドを製品検証の前提としない。`VmGate.local.json` や専用発行資格のための追加開発を行わない。
- APP-30-COLD-NAV01 で判明した VM 固有問題は専用構成の廃止によって解消する。製品 General の未起動時（cold）の「前／次」の実環境検証は維持する。

## DEC-003 GeneralShellTest の廃止

状態 **RETIRED**（APP-30-BUILD-MODE-CLEANUP01）

- 製品 General による代替実環境検証後に撤去する。
- 専用 SID・SessionId バインドによる publish は不要とする。専用ゲートと UI 制限の追加開発は禁止する。
- 製品と共用する有用な安全機構は維持する。

## DEC-004 ビルド構成の最小化

状態 **SUPERSEDED**（DEC-014）。以下は当時の判断。

- General を製品版兼 VM 実環境検証用とし、製品と同一のバイナリ・機能・起動経路を検証する。検証のためだけに製品の動作を変更しない。
- UiReview は維持し、ShellChecks は General ベースへ集約する。Disabled は暫定維持とし、WPF は今回の整理対象外とする。
- 実行環境や実行時の設定で合理的かつ安全に解決できる場合は、新しいビルド構成を増やさない。

## DEC-005 製品安全機構の維持

状態 **ACTIVE**

- 発行 journal と結果不明時の停止を維持する。
- 排他、IPC 分離、自アプリ AUMID の保護を維持する。
- 設定の改訂照合と原子的保存を維持する。
- 既存設定・履歴・登録・バックアップを保全する。
- 廃止対象を撤去する際も、製品の安全機構を維持する。
- Shell 発行の結果が不明な間も、利用者の編集作業と設定データの保全を優先する。通常編集と、改訂照合および原子的保存などの既存条件を満たす通常保存を許容する。
- 保存済みの設定、復旧用の発行 journal、確定済みの実効構成（snapshot）は独立して保全する。通常保存で発行 journal を削除・上書きせず、確定済みの実効構成も更新しない。
- 未確定 journal がある間は、既存の操作ガードで、自動同期による発行、確認なしの明示反映、JumpList の前／次への切り替えによる発行、登録可能件数の測定開始を抑止する。
- 利用者が確認した明示反映では、選択済みの保存構成を既存仕様に従って再発行できる。復旧結果が確定するまで復旧情報を保全し、過去の snapshot を設定へ書き戻さず、保存済みの編集内容を維持する。

2026-12-08、APP-30-RELEASE-POLISH01-COMMIT01 で上記の運用を確定した。根拠は APP-30-RELEASE-POLISH01 の実装照合と、既存テストおよび隔離環境での追加 Fake 検証。通常発行の結果不明を実 Shell で誘発する確認は未実施。

## DEC-006 発行済み実効構成の更新条件

状態 **ACTIVE**（2026-12-02、APP-30-SHELL-SNAPSHOT01-RESUME02）

- 明示反映、自動同期、前／次、使用中リスト削除に伴う切り替えを含め、通常の Shell 発行が確定した時点で、最新の実効構成を原子的に置き換える。初回も同じ条件とする。
- 編集や発行を伴わない保存では更新しない。欠損を理由とする追加発行は行わない。失敗時は以前の確定記録を維持し、結果不明時は journal も保全する。
- 将来の測定用一時発行は更新対象外とし、復旧成功時は実効結果で更新する。

## DEC-007 JumpList 登録件数と表示件数の測定方針

状態 **ACTIVE**。APP-30-SLOTS01-RESUME02 で対話型測定、測定状態の永続化、確定済み実効構成からの明示復旧を実装。

- 通常登録に Launcher 独自の件数上限を設けない。登録可否と Explorer の実表示件数は Windows Shell に委ねる。表示可能件数や `BeginListSlots` を理由に登録項目を切り捨てない。
- 発行失敗時は理由を通知し、登録データを保全する。既存の Shell 状態判定と復旧契約を維持する（DEC-005、DEC-006）。
- 測定用アイテムは 1 カテゴリ 100 件固定とする。100 件は診断用のサンプル数であり、登録上限には使わない。全 100 件が表示された場合は下限値として扱う。
- レジストリ設定値の入力範囲 1〜100 を維持する。
- 計数と復旧は Debug／Release で共通とする。実 Shell・Explorer での計数と復旧の確認には製品を使用する（DEC-014）。
- 根拠は 2026-12-02 のユーザー決定、ShellInterop の SHELL-DD-001、および [preview.5 正式リリース](https://github.com/moz65535/ShellInterop.Core/releases/tag/jumplist/v0.2.0-preview.5) と引き継ぎ（SHELL-JL-COUNT-LIMIT-REMOVE01-RELEASE-DOC-CLOSE01）。

## DEC-008 General の MSI 配布と更新時の JumpList

状態 **SUPERSEDED**（APP-15 の採用方針、2026-12-06 のユーザー再確認。2026-12-07 に DEC-009 へ移行。以下は当時の判断）

- General の MSI には Advanced Installer Freeware Simple を使用する。
- MSI 更新では設定と登録アイテムを保持する。データの保持は後続の実機検証の合格条件とする。
- 更新後に Windows Shell の JumpList が表示されなくなる場合がある。既知の仕様として許容し、更新前後の表示維持は合格条件に含めない。必要な場合は利用者がアプリの「JumpListに反映」を実行して再発行する。
- 消失の原因調査・再現検証・防止策・自動復旧は対象外。表示維持を目的とした RemoveExistingProducts の順序変更、MSI の直接書き換え、独自 CustomAction は行わない。
- タスクバーピンの扱いに関する追加仕様はここでは定めない。現行 APP-30 の MSI 作成と実機検証は後続工程とする。

## DEC-009 General の Inno Setup 採用

状態 **ACTIVE**（2026-12-07、APP-30-INNOSETUP-ADOPT01）

- General の正式インストーラーには Inno Setup 7.1.1 を採用する。Advanced Installer を今後の標準採用対象から外し、過去の成果物と検証記録は保全する。独自 Setup は DEC-001 の廃止を維持する。NSIS は採用せず、MSI 形式は必須としない。
- Inno Setup の標準機能を優先し、Pascal Script は必要最小限に留める。外部プラグインと独自補助 EXE は不要。ISS を Git で管理し、ISCC による無人ビルドを標準とする。[ビルド手順](../installer/inno/README.md)を参照。
- 根拠は APP-30-INNOSETUP-POC01、APP-30-INNOSETUP-POC01-UNINSTALL01、および APP-30-INNOSETUP-VM-VERIFY01 の実機検証 7 大項目 PASS。非昇格導入、配置と LNK／AUMID、設定保持更新、各アンインストール経路と削除失敗時の通知を確認した。
- 同一 AppId で上書き更新し、設定・登録アイテム等を保持する。AUMID と正式配置先も維持する。更新後の JumpList 表示消失は許容し、必要時は利用者が「JumpListに反映」で再発行する。表示消失の防止・再現試験・自動再発行／復旧、および旧 MSI からの移行処理は要求しない。
- 独自の削除エンジンは追加しない。選択式の完全アンインストールを含む運用仕様は [Launcher.Avalonia README](../src/Launcher.Avalonia/README.md) を参照。
- 正式公開・第三者への再配布は保留し、公式ライセンス、アプリと同梱資産の配布条件、通知と署名の扱いを別工程で確認する。

## DEC-010 製品ライセンスと第三者通知

状態 **ACTIVE**（2026-12-07 のユーザー決定、APP-30-DISTRIBUTION-NOTICES01）。

- 製品本体は MIT（Copyright (c) 2026 moz）。GitHub でソースを公開する方針とし、公式製品は無償配布する。MIT の条件に従い商用利用・改変・再配布を許諾する。
- ANGLE と現行の描画設定・依存関係を維持する。General の ZIP と Inno Setup では共通の第三者通知と上流原文を同梱する。
- 判明した追加義務は正式公開前に対応する。ANGLE の D3D11/HLSL・共通層・公開ヘッダー等の帰属と通知範囲には未確定事項が残る。不足が判明した場合は通知と必要な対応を更新する。
- 本工程は配布文書と同梱の整備を対象とする。正式公開の判断は、配布物と適用条件の最終確認後に行う。

## DEC-011 公開リポジトリの履歴と公開前整理

状態 **ACTIVE**（2026-12-07、APP-30-PREPUBLIC-CLEANUP01）

- 既存 GitHub リポジトリを公開先とし、承認時点の 71 コミットを履歴の書き換えなしで維持する。
- 開発環境固有のアカウント名・パスと内部 Notion の URL・ページ識別子・参照文脈は、履歴への残存を許容する。最新の文書と補助スクリプトを公開向けに整理する。
- 公開前整理の範囲はソースと文書の整備。公開操作と正式配布の判断は別工程とし、正式バイナリの適用条件・署名方針・最終配布物を確認する。

## DEC-012 General の正式配布経路をインストーラーに統一

状態 **ACTIVE**（2026-12-08、APP-30-HELP-MENU01 のユーザー指示）

- 一般ユーザー向けの正式バイナリは DEC-009 の Inno Setup EXE に一本化する。AUMID が設定されたショートカットと正式配置先を共通化し、設定保存先や Windows Shell との連携で配備方式が混在することを防ぐ。
- ビルド済み ZIP は開発・内部検証用として生成手順・既存成果物を維持する。ポータブル版は提供せず、ZIP 展開のみでの利用は正式サポート対象外とする。EXE の起動条件は変更しない。
- DEC-010 の通知同梱と DEC-011 のソース公開方針を維持する。GitHub が自動生成するソースアーカイブは、ビルド済み ZIP とは別のもの。署名と正式公開の判断は後続工程とする。

## DEC-013 初回正式版の未署名配布

状態 **ACTIVE**（2026-12-08、APP-30-RELEASE-POLISH01 のユーザー指示）

- 初回正式版 1.0.0 のアプリ EXE と Inno Setup インストーラー EXE は、コード署名を付けずに配布する方針とする。個人開発の無料 OSS として、署名証明書や署名サービスの継続費用を抑える。
- OSS 向けの無料コード署名サービスを利用できる場合は、将来の署名付き配布を検討する。既存の署名対応は維持する。
- 正式配布元は GitHub Releases とし、DEC-012 に従ってインストーラー EXE を提供する。正式候補の生成後に SHA-256 を確定し、公開時に添付ファイルと照合できるようにする。チェックサムはコード署名の代替ではない。
- この判断は初回正式版の署名方針を定める。正式配布物の生成・照合と実際の公開承認は別工程とする。

## DEC-014 Avalonia 製品構成を Debug／Release に統一

状態 **ACTIVE**（2026-12-08、APP-30-BUILD-MODE-SIMPLIFY01 のユーザー決定）

- Debug／Release とも従来の General の製品動作を提供する。AUMID、保存先、IPC、配備、DEC-005〜007 の復旧契約を維持する。WPF の比較資産は維持する。
- 独自モード、UiReview の模擬経路、ShellChecks は **RETIRED**。本体の起動から検証用分岐を外し、重要な異常系は Avalonia 製品アセンブリを参照する独立テストに残す。
- 実 GUI・実 Shell は Hyper-V 上の製品と WinApp CLI で確認する。構成統一とソース撤去を今回の対象とし、新しい製品バイナリの実 VM・実 Shell・正式 Setup 検証は後続とする。

## DEC-015 製品の表示名と内部識別子の分離

状態 **ACTIVE**（2026-12-09、APP-31-PRODUCT-NAME-FIX01 のユーザー指示。APP-31-PRODUCT-NAME-FIX02 で LNK 名と CompanyName の方針を改訂）

- 利用者向けの正式製品名は「JumpList Launcher」とする。実装フレームワーク名の Avalonia は、Setup・アプリ一覧・アンインストール画面・ウィンドウタイトル・About・EXE／DLL／Setup のバージョン情報・README／ユーザーガイドの製品名に使わない。技術説明、第三者ライセンス・著作権表示、WPF との比較・開発履歴での Avalonia の記載は維持する。
- 表示名と内部識別子を分離する。`Launcher.Avalonia.exe` 等の内部ファイル名、プロジェクト名・名前空間、AUMID（`Moz.JumpListLauncher.Avalonia.General`）、Inno Setup AppId、正式配備先、設定保存先・形式、IPC・mutex 識別子、ショートカットの起動対象・引数・作業フォルダー、JumpList の発行・測定・復旧処理は、表示名の変更を理由に変更しない。
- 利用者向けの正式名称は「JumpList Launcher」、EXE／DLL／Setup の CompanyName とインストーラーの Publisher は「Moz」とする（製品 csproj の `Company` と ISS の `AppPublisher`）。第三者 DLL・第三者の著作権表示は変更しない。
- 正式な Start Menu のショートカット名は `JumpList Launcher.lnk` とする（FIX02 のユーザー承認による改訂）。1.0.0 の `JumpList Launcher Avalonia.lnk` からの更新では、ISS の `[Code]` が、旧 LNK の対象 EXE・作業フォルダー・引数が自アプリの配備先と一致すること（所有確認）を確かめたうえで、同一ディレクトリ内でリネームして新名称へ移行し、続く `[Icons]` が同じパスを更新する。新名称が既に存在し自アプリのものでない場合、リネームが失敗した場合は、新名称の作成を見送り旧 LNK を残して起動経路を維持する。新旧とも自アプリのものなら旧のみを削除する。他製品・ユーザー作成の LNK は上書き・削除しない。アンインストールでは、所有確認済みの旧名称 LNK だけを正確なパスで削除する。無条件削除・ワイルドカード削除・タスクバー内部のピンファイルやレジストリの直接操作は行わない。
- （2026-12-09 追記）後続の APP-31-UPDATE-VERIFY01 で、更新後のピン・JumpList・設定の維持、LNK 名称移行、再インストール、通常アンインストールは実機で PASS。下記の残る制限は「受容した既知の制限」を参照。以下の記述は当時の未検証事項の記録として残す。
- リネームだけで既存ピン・JumpList の維持が保証されるとは判断しない。実 Setup の上書き更新・同一バージョンの再インストール・アンインストール・新規導入、および実 Shell でのピン維持は後続 VM 検証（limited-vm-verification-plan.md）で確認するまで未検証である。更新が途中で失敗した場合の Inno Setup のロールバックによる LNK の扱いも実機では未確認である。
- （改訂前の方針・記録）FIX01 では次のとおり名称を維持していた：Start Menu のショートカット名は `JumpList Launcher Avalonia.lnk` を維持する。Inno Setup は更新時に、新しいスクリプトにないショートカットを削除しないため、名称を変えると旧 LNK が残って重複する。旧 LNK の無条件削除・再作成、再ピン留めの強制、専用移行機構は設けない方針のため、1.0.0 からの更新でピンと JumpList を確実に維持できる現名称を維持する。名称を変更する場合は、実機の更新試験でピン維持を確認したうえで、ユーザーの明示的な承認を得る。
- 配布ファイル名は `JumpListLauncher-win-x64-<version>-setup.exe` とする。公開済み 1.0.0 の Setup 名（`JumpListLauncher.Avalonia-win-x64-1.0.0-setup.exe`）は変更しない。1.0.1 の公開（APP-31-RELEASE01）に合わせ、README の最新版案内を新しい Setup 名へ更新し、1.0.0 のリンクは履歴として残す。

**受容した既知の制限**（2026-12-09、APP-31-RELEASE01 のユーザー指示による 1.0.1 公開時の判断）

APP-31-UPDATE-VERIFY01 は PARTIAL で、通常更新、既存ピン・JumpList・設定の維持、LNK 名称移行、正式アイコン、製品名、再インストール、通常アンインストールは PASS。8-B（Inno 標準のアンインストールログ処理による旧名称 LNK の誤削除）は FAIL のまま記録を維持する。APP-31-LNK-UNINSTALL-FIX01-REV01 は PARTIAL（調査完了・製品変更なし）。以下を既知の制限として受容し、1.0.1 を公開する。

- A. 1.0.0 から更新した環境では、Inno のアンインストールログに旧 LNK パスが残る。更新後に同じパスへ別の LNK を作成すると、アンインストール時に削除される場合がある。
- B. 製品独自の LNK 所有判定は対象 EXE・引数・作業フォルダーの照合で、AUMID は照合していない。
- C. 更新前から存在するタスクバーのピンや JumpList の見出しに旧名称が残る場合がある。通常の起動・JumpList の利用は維持される。
- D. 更新が途中で失敗・中断した場合の LNK 名称移行のロールバックは実機未検証。
- E. Windows 設定の「インストールされているアプリ」画面は UIA 取得失敗により未観測。アンインストール登録自体は確認済み。

理由：簡潔な公式の修正手段が見つからず、独自の回避処理は製品の複雑化とリスク増を招くと判断した。`UninstallLogMode` の変更や追加の修正は行わない。これらの制限は README のユーザーガイドと Release Notes に利用者向けに記載する。この判断は 1.0.1 公開工程の成功を意味し、過去の VM 検証の PARTIAL と 8-B の FAIL を取り消すものではない。

## 根拠資料

- APP-30-BUILD-MODE-AUDIT01 は各構成と製品 General への集約案を整理した初回監査。独自 Setup／SetupChecks の維持案は APP-30-BUILD-MODE-AUDIT02 の依存関係再監査・改訂案と今回の決定により更新された。
- APP-15 では 2026-11-19 に Advanced Installer Freeware Simple MSI を隔離 PoC で検証し、2026-11-20 に旧 General の運用へ採用した。旧方式の経緯は APP-30-BUILD-MODE-AUDIT02 が照合した生成物・VM 記録・README コミットも根拠とする。現行 General の方式は DEC-009 を参照。
- APP-15 の CLOSE01 単体完了報告原本は AUDIT02 で未取得。APP-30-COLD-NAV01 の個別記録も AUDIT01 で未確認。いずれも原本確認済みとして扱わない。
