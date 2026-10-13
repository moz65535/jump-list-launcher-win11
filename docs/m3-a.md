# M3-A: models, settings persistence and group management

Implementation date: 2026-10-13 (Asia/Tokyo). Final acceptance requires external review.

## Runtime integration

M2 used integer groups 0/1 in `IpcProtocol.cs`, restored `state.json` during
`App.OnStartup`, and saved after successful JumpList Apply. Production startup now
uses `JsonSettingsStore.LoadOrMigrate` and `GroupController(LauncherSettings)`.
`settings.json` is the sole current source of truth; the old store is retained for
M2 compatibility tests but is not called by production startup.

`GroupController` owns read-only snapshots. IDs are init-only GUIDs; supported
operations preserve registered IDs. Group names may duplicate. Order is
nonnegative and ties sort by GUID. Explicit reorder/move operations normalize
affected orders; reading a file does not normalize it. NEXT/PREV wrap through
enabled groups. Removing the final enabled group is forbidden as well as
disabling it. Deleting a populated group requires another existing destination;
items are appended there, never implicitly deleted. `FindItem(Guid)` is the
lookup seam for M3-B.

The integer controller API now represents a position in the sorted group list
for the existing UI/logs; persisted selection uses only `ActiveGroupId`.
JumpListService keeps its existing Apply/commit/rollback ordering.

M3-A-R1 (2026-10-13) separates persistence from the Apply/controller commit
failure boundary. A false save result or a thrown save exception retains both
the newly accepted Shell list and controller selection, records the cause in
the service log and `LastSaveResult`, and returns the existing success response.
The next operation remains available. Apply/controller commit failure restores
the previous controller GUID before reapplying the previous Shell tasks; if
restoration fails, ShellStateKnown is false. Persistence is not attempted for
an uncommitted change. The M2 constructor and IPC wire protocol are unchanged.

`M2JumpTasksAdapter` retains the original four direct application tasks and helper
navigation tasks, selected by stable sample item IDs and current GroupId/order.
It supports sample renaming, moving, disabling and reordering. New item IDs and
changed execution types/targets/arguments/working directories/window states or
administrator flags are deliberately deferred, rather than running a stale
sample executable. Sample icons still use the existing Shell representation.
General item-to-JumpTask construction belongs to a later milestone.

## JSON and protection policy

Default path: `%LOCALAPPDATA%\JumpListLauncher\settings.json`; the existing
`JUMPLIST_LAUNCHER_DATA_DIRECTORY` override remains available for isolated tests.
SchemaVersion is 1, independent of IPC v1. JSON is indented UTF-8 without BOM;
enums use readable strings and reject numeric values. Required model members
must be present; blank names/targets, null arguments, null collections/options,
empty/duplicate IDs, dangling references, unknown enums and inactive selection
are rejected with paths and error codes. Optional text retains null or empty
string exactly; no file existence check is part of settings validation.

Unknown properties and duplicate JSON properties are rejected. This is an
explicit conservative compatibility policy to prevent silently dropping data
on a subsequent save. Unsupported schema versions are checked before model
deserialization. Limits: 4 MiB serialized/file size, 1,000 groups, 10,000 items,
32,768 UTF-16 code units per text field. Resource indexes may be negative.

Stores for the same absolute path share an in-process lock for load, save and
migration. Save validates the model and serialized snapshot, checks the existing
primary file, writes a unique same-directory temporary file, Flush(true), closes,
then uses File.Move for initial creation or File.Replace with `settings.json.bak`
for replacement. The backup is the previous valid generation from the first
successful replacement onward. A bad primary cannot overwrite itself or its
normal backup. Replacement/write errors are logged and temporary cleanup is
attempted; valid runtime/Shell selection remains accepted if persistence fails.
Cross-process concurrent settings editing is not implemented in M3-A.

Read results distinguish missing, loaded, invalid syntax, missing required fields,
unsupported version, invalid data, oversized data, I/O errors and migration
errors. A valid backup is returned only as RecoveryCandidate and is never
automatically restored. A missing primary with any existing backup requires
explicit recovery. Orphan temporary files are not promoted or deleted on load.
Startup failure logs the structured cause and exits with code 1, preserving
files and the previous Shell list; no defaults or IPC server are started.

## Migration and deferred work

Migration runs only when both new primary and backup are absent. Missing legacy
state means initial M2 group 0. Existing legacy state must be a JSON object with
exactly one integer `group` field, 0 or 1; unknown or malformed legacy data is
reported rather than guessed. Stable reserved GUIDs map M2's two groups/four
samples, making retry safe before the first successful save. Afterwards the
saved GUIDs are read unchanged. Old `state.json` is never written or removed.

AppSettings values are saved only: no sign-in registration, minimize-on-start,
close behavior, navigation/display customization or log-policy changes are
activated in this milestone. Defaults match current safe behavior. ShortcutMode
defaults provisionally to Reference; both modes and SourceShortcutPath survive
round-trip without importing LNK/URL contents.

M3-B must resolve the design conflict between one request per connection and
Hello followed by a business command on the same connection. Windows token,
ACL and session boundary feasibility must be checked before client-authentication
implementation. No IPC, native helper or project configuration changes were made.

## Verification boundary

Both managed configurations and combined Debug/Release x64 solutions must build;
both configurations run all managed/native tests. Tests use isolated artifact
directories, including real WPF startup, Shell Apply, minimized IPC, shutdown,
restart restoration, M2 migration and rejection of corrupt/future settings.
Automated Shell Apply success is not proof of the right-click menu's visible
contents or of manually launching an application from it. Human visual/manual
checks remain unperformed; see the dated M3-A completion report for exact results.

The repository had no HEAD at the start. Existing Export-ReviewDiff.ps1 supports
this using an empty disposable index and includes all existing and new sources,
not just M3-A. It checks applicability to that empty index. The normal Git index
is preserved; no commit or push is performed.
