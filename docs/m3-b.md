# M3-B IPC v2・単一インスタンス・未起動時復旧

2026-10-13。M3-AベースラインHEADは4c7589ca86375334b0547c08f49b2469e20195a2。
M3-Bは外部レビュー/実機確認待ちです。実際のアイテム起動・UAC・M3-Cは未実装です。

## エンドポイントと接続単位

v1: `JumpListLauncher.v1.{UserSid}.session-{SessionId}`。固定8バイトと応答を維持。
v2: `\\.\pipe\JumpListLauncher.{UserSid}.{SessionId}.v2`。.NETには接頭辞なしで指定します。
両言語とも現在のWindowsユーザーSIDと実SessionIdから名称を作ります。

v2は1接続につきHello交換1回＋業務要求最大1回です。最初に業務要求、Helloの重複、
余分な業務フレームを処理しません。業務応答の消費/切断を有界で待ち、接続を解放します。
サーバーはエンドポイントを保持した単一受信ループです。複数クライアントは接続を待ちます。
v1とv2のグループ変更は同じJumpListServiceをUI Dispatcherで呼びます。

## フレームとJSON

10バイトヘッダーはMagic=ASCII JLP2、Version=2、Flags=0、長さ=uint32ビッグエンディアン。
後ろにUTF-8 JSONを置きます。上限64KiB、JSON深度16。長さを検証してからペイロードを確保します。
分割読込、不足フレーム、不正ヘッダー、UTF-8、JSON型、重複キー、不正Unicodeエスケープを拒否します。
GUIDは空でないD形式（36文字）です。未知メジャー/マイナーは交渉・要求で拒否します。

Helloはtype、requestId、supportedVersions、clientを要求し、拡張メタデータを許容します。
共通バージョンは現在2.0だけです。HelloResponseのselectedVersionとrequestIdをC++が検証します。
追加メタデータreadyはShell初期化完了を表し、Mutex/パイプの存在と区別します。
ready=falseならC++は業務要求を送らず、100ms単位で5秒までHello接続を待ちます。

業務要求はtype=request、requestId、command、protocol={major:2,minor:0}、payloadだけを受け付けます。
NextGroup/PreviousGroupのpayloadは空オブジェクト、RunItemはitemIdだけです。
任意のpath、arguments、environment、workingDirectoryや他の未知フィールドを許可しません。
SelectGroup/未知コマンドはUnsupportedCommandです。

応答はtype=response、同じrequestId、protocol、status、errorです。
acceptedはグループ変更がShell/内部状態で成立した意味で、保存成功の保証ではありません。
rejectedは検証/準備/未対応による拒否、failedは処理失敗/結果不明です。
RunItemはItemNotFound、ItemDisabled、UnsupportedCommandを区別し、実行せずacceptedを返しません。
M3-Cの接続境界はIpcV2Dispatcher.ValidateRunItemとAppの要求ディスパッチです。

主なコード: InvalidFrame、PayloadTooLarge、InvalidJson、ProtocolViolation、UnsupportedVersion、
UnsupportedCommand、InvalidRequestId、InvalidItemId、ItemNotFound、ItemDisabled、AccessDenied、
NotReady、Busy、InternalError、Timeout。起動系の将来コードはM3-Cで定義します。
クライアントの状態判定はerror.codeを使い、error.messageは比較しません。

## requestId・期限・重複抑制

業務ごとにC++がGUIDを生成し、接続準備/安全なNotReady再試行では同じIDを使います。
別のユーザー操作は別のIDです。サーバーは最大1,024件、完了から2分のキャッシュを持ちます。
処理中の同一内容はBusy、完了済みは保存応答、同じIDで別内容はInvalidRequestIdです。
未期限切れIDを容量確保のために追い出さず、満杯なら未処理Busyを返します。
処理の応答期限が切れても、まだ実行中のIDは予約を維持し、遅れて終わった結果を保存します。
プロセス再起動やキャッシュ期限を越える永続的重複排除は保証しません。

| 期限 | 初期値 |
|---|---:|
| 接続 | 1秒 |
| Hello送受信 | 1秒 |
| ヘッダー受信 | 1秒 |
| ペイロード受信 | 2秒 |
| 検証・業務応答 | 2秒 |
| 起動ゲート取得/起動後準備待ち | 各5秒 |

定数はC# IpcTimeoutsとC++ V2Timeoutsに集約しました。受信は段階ごとの期限に加えHello全体/業務応答全体の期限も適用します。
Hello-onlyの準備待ちは業務要求の再送ではありません。業務前のbroken-pipe再接続と、
副作用なしのNotReady再試行はそれぞれ最大2回、100ms/500msバックオフです。
Busyは処理中の可能性があるため自動再送しません。送信を始めた後の応答喪失・不正応答・
Timeoutでは自動再送/自動起動/v1フォールバックを行いません。
UAC完了までIPC接続を保持する処理はありません。

## 単一インスタンスと復旧

本体Mutex: `Local\JumpListLauncher.{UserSid}.{SessionId}.instance`。
ヘルパー起動ゲート: `Local\JumpListLauncher.{UserSid}.{SessionId}.startup`。
名前のSID/Sessionはパイプと同じで、DACLはログオンSIDに限定します。
本体はUI起動初期にMutexを所有し、二重起動は設定/ログ/IPC/Shellを作る前に終了します。
通常/バックグラウンドの二重起動とも既存ウィンドウを復元/前面化しません。
所有スレッドで解放し、異常終了によるabandoned Mutexも再取得可能です。

ヘルパーは最初にv2へ接続します。v2が明確に存在しない場合だけ、利用可能なv1でNext/Previousを
処理できます。v2のBusy、アクセス拒否、交渉失敗、業務送信後の不明状態でv1へ切り替えません。
回帰用の明示的`--ipc-v1 --next/--prev`は自動フォールバックではなく、同じ保護付きv1を直接使います。

両パイプが存在しなければ起動ゲートを取り、v2と本体Mutex所有状態を再確認します。
Mutexが所有されていれば起動途中として待ちます。存在するだけの未所有/abandoned Mutexは起動済みとは扱いません。
起動はJumpCommand.exeの隣接Launcher.exeを明示パス・固定--backgroundでCreateProcessします。
PATH、作業ディレクトリ検索、個人用パス、他フォルダ探索は使いません。
開発のWPF/テスト出力ではDLL/runtimeconfig等も同じフォルダに配置されます。
将来の配置も両EXEと本体の実行依存ファイルを同じ信頼するフォルダに置く必要があります。

起動ゲート中に再確認・起動・パイプ準備待ちを直列化します。本体はこのゲートを取らず、
ヘルパーは本体Mutexを待ち続けないため循環待ちはありません。
起動後の本体早期終了、欠落/不正EXE、準備期限切れはログと終了コードを返します。
原則一度の起動判断です。業務前の切断で本体が未起動と再確認された場合のみ有界で再検討します。
昇格したヘルパーからの自動起動はAccessDeniedとして拒否し、昇格トークンを本体へ継承しません。
通常権限ではUACを要求しません。

ネイティブ終了コードは0成功、2引数不正、3本体/配置不在または起動失敗、4期限切れ、
5構造化拒否、6通信/交渉/処理失敗です。新しいRunItemは既存JumpTaskに公開していません。

## セキュリティ境界と未検証事項

v2パイプは既存v1と同じ継承無効のDACL、ログオンSIDのみ許可、NETWORK SID拒否、現在ユーザー所有です。
Helloと業務要求の読込後、RunAsClientで実際の接続トークンのTokenUser/TokenSessionIdを照合します。
本人確認のためのPID→プロセス探索は使わず、PID再利用を認証の根拠にしません。
クライアントはIdentificationレベルで接続し、サーバーへの強い偽装権限を渡しません。
ネイティブ側もサーバー所有者とセッションを追加確認します。

同一ユーザー・同一ログオンの任意プロセスを正規JumpCommandと完全に区別しません。
署名必須にはしておらず、未署名開発ビルドを許可します。パス/署名/親PIDだけを認証には使いません。
配置フォルダを書き換えられる同一ユーザーや、同一名前空間への妨害から完全に保護できる保証はありません。
新規任意アプリ起動・UAC/EPM回避・権限委譲を実装していません。

参考一次資料:
- [Named pipe security](https://learn.microsoft.com/en-us/windows/win32/ipc/named-pipe-security-and-access-rights)
- [RunAsClient](https://learn.microsoft.com/en-us/dotnet/api/system.io.pipes.namedpipeserverstream.runasclient)
- [Mutex ownership/abandonment](https://learn.microsoft.com/en-us/windows/win32/sync/mutex-objects)

ACL実体、本人トークンとの正常な照合、SID/Sessionの不一致判定は自動確認しています。
別ユーザー/別ログオンセッション/リモートホストからの実接続拒否、異なる整合性レベル、署名検証は未実施です。
アカウント追加、レジストリ変更、Explorer再起動は行いません。
手動の黒窓・メニュー・ピン留め確認は[m3-b-smoke.md](m3-b-smoke.md)へ残します。
