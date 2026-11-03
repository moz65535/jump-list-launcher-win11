# Dev RunItem / window messages

Dev uses `JumpRunAsm.exe --run-item <Guid.ToString("N")>` for managed user items,
and preserves the four unchanged direct sample links. Navigation still uses
`JumpNavAsm.exe` with `n` / `p`. Stable retains JumpCommand and IPC v1/v2.

The Dev message-only receiver class remains
`JumpListLauncher.Win11.Dev.AsmNavigation.v1`. Message values are 0x8050
(navigation), 0x8051 (RunItem), 0x8052 (Activate). Tests append a unique `.test-`
scope. No pointer crosses process boundaries. The first sixteen hex digits of
the normalized GUID become unsigned WPARAM, and the last sixteen become the
LPARAM bit pattern. The receiver reconstructs both as `x16`, then parses `N`.

RunItem requires a running Launcher. Absence, failed discovery/post, queue
failure or shutdown drops the request. There is no ACK, replay protection,
retry, ready handshake or recovery launch. Helper exit code zero indicates
only termination; it does not mean that the item started. Results/errors are
recorded by Launcher. Saved in-memory settings, enabled item/group checks,
Shortcut restrictions and ItemLaunchService launch policies are unchanged.

The helper checks class, HWND_MESSAGE, live HWND/PID, process lifetime, exact
same-directory Dev image path, session and token user SID. This validates the
destination, **not the sender**. A process can bypass this helper and post a GUID
directly. Window messages do not provide IPC v2 sender authentication. Same or
higher integrity callers may trigger registered enabled actions, including a
UAC prompt for an explicitly elevated item. UIPI filtering is not relaxed; no
arbitrary path is accepted. Handle reuse between the final check and posting
cannot be excluded atomically. No successful post guarantees processing.

Duplicate Dev startup retains the existing logon-scoped mutex and posts Activate
itself. Only this discovery has a 2.5 second / 25ms bounded initialization window;
it waits for no response. If unavailable, the second process exits without
becoming another resident instance. Show/restore/Activate respects Windows
foreground restrictions. No fallback pipe or native child is started.

Dev starts no v1/v2 pipe server. Existing transport implementation and C++ tests
remain for Stable/legacy fixtures. IpcRequest/IpcReply are still shared internal
dispatch result types; their presence is not a live pipe connection. IpcLog is
the retained application logger. Dev's diagnostic button reports its transport
without invoking JumpCommand. Build-Native builds the old helper for Stable or
explicit IncludeTests only. Dev publish excludes JumpCommand. Framework-native
runtime DLLs (including vcruntime140_cor3) must not be removed as if they were
the old helper's CRT dependency.

Candidate schema stays `JumpListLauncher.Dev.Candidate/1`. New manifests and
validation evidence declare `CommunicationMode: DevWindowMessages/1`, require
JumpRunAsm and JumpNavAsm and reject JumpCommand. Undeclared legacy candidates
retain their old required files. Unknown modes are rejected. No deployment or
Shell update is performed by build/test/candidate generation.

Isolated validation: build both channels in a source copy. Run scoped
DevRunItemReceiverTests / DevRunItemEndToEndTests / DevNavigationReceiverTests;
the end-to-end fixture creates only private settings and a LaunchProbe target.
Do not run legacy integration tests against the production namespace. Do not
run scripts/Test.ps1 or P2b-A Job/Mock tests as part of this change.
