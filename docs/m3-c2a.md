# M3-C2a: reference shortcuts to ordinary executables

`RunItem` still receives only a registered item GUID and request ID. Canonical
settings, enabled item/group checks and the existing request-ID cache are used.
No C++ helper, IPC protocol, schema or registration UI changes are required.

## Reference representation and precedence

- `TargetType.Shortcut`, `ShortcutMode.Reference`, `Target` = absolute `.lnk` path.
- `SourceShortcutPath` may be absent/empty or equal to `Target` (case-insensitive).
  A different source is rejected; it is never used as an alternative launch path.
- The link supplies executable, arguments, working directory and window state.
  Environment variables in target/directory are expanded; arguments are preserved.
- Item `Arguments` must be empty, `WorkingDirectory` absent/empty, `WindowState`
  `Normal`, and `RunAsAdministrator` false. Non-default item settings are rejected
  rather than silently overriding or ignoring them.
- Schema v1 cannot distinguish an omitted default from an explicit empty argument
  string or explicit `Normal`. These values therefore mean no item override for
  reference links. Clearing link arguments, forcing Normal, and other item-level
  overrides are unsupported. Import is also unsupported. The model is unchanged.
- A link without a working directory uses the executable's parent directory,
  through the same validation and process-start code as ordinary EXE items.

## Reading and launch boundaries

The reader checks the Shell Link header and saved flags with a read-only file
lease, then uses `IPersistFile.Load`, `IShellLinkW.GetPath(SLGP_RAWPATH)`,
`GetArguments`, `GetWorkingDirectory`, `GetShowCmd`, and
`IShellLinkDataList.GetFlags`. The lease prevents writing/replacing the link
during parsing. COM is released in `finally`; returned process handles are
disposed by the existing launch service. Reader/start delegates allow targeted
failure and process-start tests without launching user applications.

No `Resolve`, `Save`, ShellExecute, installer invocation, tracking search or
link recursion is used in the launch path. Missing/moved targets are not searched
for or repaired. This avoids resolution dialogs and broad searches; ordinary
file I/O and COM calls have no hard timeout, so slow/offline storage remains a
limitation. Network-path latency was not tested.

Only an existing absolute `.exe` target is accepted. Folder, `.url`, URI/Steam,
document, another `.lnk` (including cycles), empty/non-filesystem Shell target,
MSI advertised activation, compatibility shim activation and link-to-link flags
are rejected. Generic Shell/installed-app activation is not implemented.
The link's icon and other Shell activation properties are not applied.

Shell show commands Normal (1), Maximized (3), Minimized (7) map to the existing
three model states and EXE process hints. Unsupported values returned by COM are
rejected. Windows Shell can normalize malformed saved show values to Normal;
the tests verify this behavior without treating it as an item override.

## Errors and elevation

Missing link/EXE returns `TargetNotFound`; invalid paths, conflicting settings,
corrupt/truncated links, unsupported link kinds/flags return `LaunchRejected`.
Managed access denial while reading returns `AccessDenied`; COM failures return
`LaunchRejected`. Existing OS process-start error mapping is retained.

Both item administrator intent and the link's `SLDF_RUNAS_USER` flag are rejected.
Saved flags are checked before COM can normalize them. `UseShellExecute=false`
and no `runas` verb are retained. A target requiring elevation (Win32 error 740)
returns `LaunchRejected` without initiating UAC or bypassing OS policy.

## Targeted verification

Generated shortcuts and LaunchProbe copies reside only under isolated
`artifacts/test-data/launch-c2a-*` directories. Normal user links, applications
and settings are untouched. Cyclic fixtures use a minimal Unicode RelativePath
Shell Link because COM's `SetPath` flattens existing link targets.

Run the same relevant cases in Debug and Release:

```powershell
dotnet test tests/Launcher.Tests/Launcher.Tests.csproj -c Debug --filter "FullyQualifiedName~ShortcutLaunchTests|FullyQualifiedName~ItemLaunchServiceTests|FullyQualifiedName~IpcV2ProtocolTests"
dotnet test tests/Launcher.Tests/Launcher.Tests.csproj -c Release --filter "FullyQualifiedName~ShortcutLaunchTests|FullyQualifiedName~ItemLaunchServiceTests|FullyQualifiedName~IpcV2ProtocolTests"
```

These cover real COM links and LaunchProbe argument/directory/window observations,
spaces/Japanese paths, rejection cases, GUID boundaries, pipe request-ID reuse,
and ordinary EXE regression. Full regression, external review and commit are
reserved for the next turn.

2026-10-14 candidate verification: Managed and combined x64 solution builds
succeeded in Debug/Release. Each configuration passed 119 related C# cases
(44 shortcut, 38 ordinary EXE, 37 IPC protocol), with zero failures/skips.
The full C# suite, C++ test execution and long-running real WPF tests were not run.

API references: [GetPath](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ishelllinkw-getpath),
[Shell Link flags](https://learn.microsoft.com/en-us/windows/win32/api/shlobj_core/ne-shlobj_core-shell_link_data_flags),
[Resolve behavior](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ishelllinka-resolve).
