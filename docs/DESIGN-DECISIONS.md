# JumpList Launcher Avalonia の設計判断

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

状態 **ACTIVE**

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
- 結果不明時の通常編集・設定保存の扱いは未確定とし、別工程で確認する。今回、新たな禁止仕様は定めない。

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
- General と UiReview は計数と復旧の処理を共有する。Explorer の描画、既存ピンからの warm／cold 起動、実 Shell／レジストリと VM での測定・異常終了復旧は未検証。UiReview の画面操作はユーザー確認待ち。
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

## 根拠資料

- APP-30-BUILD-MODE-AUDIT01 は各構成と製品 General への集約案を整理した初回監査。独自 Setup／SetupChecks の維持案は APP-30-BUILD-MODE-AUDIT02 の依存関係再監査・改訂案と今回の決定により更新された。
- APP-15 では 2026-11-19 に Advanced Installer Freeware Simple MSI を隔離 PoC で検証し、2026-11-20 に旧 General の運用へ採用した。旧方式の経緯は APP-30-BUILD-MODE-AUDIT02 が照合した生成物・VM 記録・README コミットも根拠とする。現行 General の方式は DEC-009 を参照。
- APP-15 の CLOSE01 単体完了報告原本は AUDIT02 で未取得。APP-30-COLD-NAV01 の個別記録も AUDIT01 で未確認。いずれも原本確認済みとして扱わない。
