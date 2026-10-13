# IPCプロトコル v1

2026-10-13のM3-Bでは以下のv1エンドポイントを維持し、別のv2エンドポイントを追加しています。
v2フレーム・Hello・認証・重複抑制・復旧の仕様は[m3-b.md](m3-b.md)を参照してください。
通常のJumpCommand --next/--prevはv2を優先します。`--ipc-v1 --next` / `--ipc-v1 --prev`は、
既存v1の回帰確認を続けるための明示的な診断モードです。v2失敗時の自動切替ではありません。

## 名前とアクセス制御

パイプ名: JumpListLauncher.v1.<現在ユーザーSID>.session-<WindowsセッションID>

Win32側は先頭に `\\\\.\\pipe\\` を付けます。.NET側はこの接頭辞を付けません。

WindowsIdentity.UserとWin32のTokenUser、Windows SessionIdを使用するため、C#とC++で同じ名前になります。同じログオンセッションに受信サーバーは1つです。FirstPipeInstanceと最大インスタンス数1により既存のサーバーへの上書きを防ぎます。

ACLは明示的な保護付きDACLです。

- TokenLogonSidで取得した現在のログオンSIDだけにFullControlを許可。
- NETWORK SID (S-1-5-2) にFullControlを拒否。
- 継承を無効化し、所有者を現在のユーザーSIDに指定。
- Everyone、Users、Authenticated Usersには許可しない。
- 管理者権限は要求しない。別ログオンやネットワーク接続は拒否する。

WindowsIdentity.GroupsはログオンSIDを公開しないため、Win32のGetTokenInformation(TokenLogonSid)を呼びます。ヘルパーは接続先パイプの所有者が現在のユーザーであることも確認し、SecurityIdentificationを指定して接続先に強い偽装権限を与えません。同じユーザー・ログオン内の任意のプログラムからの固定コマンド送信は許可する設計です。

## 固定メッセージ

Windows Named Pipeのメッセージモードです。文字列はASCII、BOM・改行・NUL終端なし、正確に8バイトです。1接続につき1要求だけ処理します。

| 方向 | 内容 | 意味 |
| --- | --- | --- |
| ヘルパー→WPF | JLC1NEXT | 次のグループ |
| ヘルパー→WPF | JLC1PREV | 前のグループ（PREVIOUS） |
| WPF→ヘルパー | JLC1OKAY | M2: DispatcherでApply・拒否項目確認・グループ確定まで成功 |
| WPF→ヘルパー | JLC1NOPE | 8バイト以下の不正メッセージを拒否 |
| WPF→ヘルパー | JLC1FAIL | ハンドラーが失敗 |

要求の読み取りバッファーは9バイトです。9バイト目または未完了メッセージを検出したら、サイズ超過と判断し、グループを変更せず接続を閉じます。巨大入力を最後まで排出せず、NOPEの送信も行いません。クライアントからはEOF/切断に見えます。短いメッセージ、不明コマンド、違うバージョン、大文字小文字違いはNOPEになります。

ヘルパーの応答バッファーも9バイトです。正確な8バイト応答以外を通信エラーとします。応答後にヘルパーが接続を閉じ、WPFが切断して次の接続を待ちます。任意のパス・起動引数・コードは受け付けません。

## 期限

- ヘルパーの接続: 最大1000ms。パイプが存在しない場合は待たずに終了コード3。
- ヘルパーの送信、受信: 各1000ms。Overlapped I/Oで期限を設ける。
- 期限切れ後: CancelIoExで中断し、回収を最大1000msだけ待つ。
- WPF: 接続後の読み取り、ハンドラー、応答、クライアント切断待ち全体で1500ms。
- WPFの次の接続の待機: アプリ終了用CancellationTokenでキャンセルする。常駐待機には要求期限を適用しない。

異常なドライバーがI/Oのキャンセルを完了しない場合、無限待機や使用中のメモリー解放を避け、小さいI/Oコンテキストをプロセス終了まで維持します。プロセス終了時にOSが回収します。障害ドライバーによるこの分岐は実機で誘発していません。

通信の各期限はI/O開始からの期限です。OSのプロセス起動・スケジューリング時間を含む絶対的な終了時間の保証ではありません。

## 終了コード

| コード | 意味 |
| --- | --- |
| 0 | ヘルプ/バージョン成功、またはOKAY受信 |
| 2 | 不正な引数 |
| 3 | WPFのパイプが存在しない |
| 4 | 接続・送信・受信のタイムアウト |
| 5 | NOPEによるコマンド拒否 |
| 6 | アクセス拒否、通信障害、切断、不正応答、FAIL、初期化失敗 |

--next / --prev以外の新しい起動引数は追加していません。従来の--help / -h / --versionと引数なしのヘルプは維持しています。

## 受理と再送

OKAYはグループ変更後に送ります。応答喪失やタイムアウトでは、既にグループ変更が実行された可能性があります。要求ID・再送・重複排除はM1では導入していません。ヘルパーは自動再送しません。

M2でも形式と期限は変えていません。OKAYはExplorerの実画面反映や状態ファイルの保存成功を保証しません。保存失敗はログに残し、適用済みのShell/動作中グループは維持します。Apply失敗・項目拒否では旧グループへ復元を試み、FAILを返します。完全なShell更新の原子性は仮定しません。

## 公式資料

- [Named pipe security and access rights](https://learn.microsoft.com/en-us/windows/win32/ipc/named-pipe-security-and-access-rights)
- [NamedPipeServerStreamAcl.Create](https://learn.microsoft.com/en-us/dotnet/api/system.io.pipes.namedpipeserverstreamacl.create?view=net-10.0)
- [GetTokenInformationのTokenLogonSid](https://learn.microsoft.com/windows/win32/api/winnt/ne-winnt-token_information_class)
- [GetOverlappedResultEx](https://learn.microsoft.com/en-us/windows/win32/api/ioapiset/nf-ioapiset-getoverlappedresultex)
- [非同期I/Oのキャンセル](https://learn.microsoft.com/en-us/windows/desktop/FileIO/canceling-pending-i-o-operations)
