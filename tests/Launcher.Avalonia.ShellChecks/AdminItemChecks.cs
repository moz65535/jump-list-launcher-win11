using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Launcher;
using Launcher.AvaloniaApp;

internal static class AdminItemChecks
{
    internal static void Run()
    {
        var root = Directory.CreateTempSubdirectory("jll-admin-item-check-");
        try
        {
            CheckSavedLaunch(root.FullName);
            CheckTargets(root.FullName);
            Console.WriteLine("PASS: administrator setting, target eligibility and simulated launch results");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static void CheckSavedLaunch(string root)
    {
        string executable = Environment.ProcessPath!;
        const string arguments = "--name \"two words\"";
        var item = new Item { Name = "Sample", Target = executable, Arguments = arguments, WorkingDirectory = root };
        var settings = new Settings { Groups = [new Group("Group") { Items = [item] }] };
        string path = Path.Combine(root, "settings.json");
#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST
        string state = Directory.CreateDirectory(GeneralFileLease.StateDirectory(path)).FullName;
        File.WriteAllBytes(Path.Combine(state, "operation.lock"), []);
#endif
        var store = new SettingsStore(path);
        store.Save(settings);

        Require(!File.ReadAllText(path).Contains("RunAsAdministrator"), "OFF preserves the old schema");
        Require(!RunItemService.Resolve(store.LoadExisting(), item.Id).RunAsAdministrator, "old setting default");

        foreach (bool enabled in new[] { true, false })
        {
            item.RunAsAdministrator = enabled;
            store.Save(settings);
            Require(RunItemService.Resolve(store.LoadExisting(), item.Id).RunAsAdministrator == enabled, "round trip");

            int requests = 0;
            void CheckStartInfo(ProcessStartInfo info)
            {
                requests++;
                Require(info.UseShellExecute == enabled && info.Verb == (enabled ? "runas" : "") &&
                    info.FileName == executable && info.Arguments == arguments && info.WorkingDirectory == root,
                    "EXE launch parameters");
            }
            ItemLauncher.Start(item, CheckStartInfo);
            Require(RunItemService.TryRun(item.Id, store, saved => ItemLauncher.Start(saved, CheckStartInfo)) is null &&
                requests == 2, "in-app and saved-ID launch requests");
        }

        item.RunAsAdministrator = true;
        store.Save(settings);
        foreach (int errorCode in new[] { 1223, 5 })
        {
            int attempts = 0;
            string? error = RunItemService.TryRun(item.Id, store, saved =>
                ItemLauncher.Start(saved, _ => { attempts++; throw new Win32Exception(errorCode); }));
            Require(error is not null && attempts == 1 &&
                (errorCode != 1223 || error.Contains("キャンセル")), "failed elevation must never be retried normally");
        }
        CheckInvalidShortcuts(root, store, settings, item);
    }

    private static void CheckInvalidShortcuts(string root, SettingsStore store, Settings settings, Item item)
    {
        string shortcut = Path.Combine(root, "saved.lnk");
        const string arguments = "--from-link \"two words\"";
        using var com = new ShellIcons.ComApartment(2);
        Require(com.Usable, "COM initialized for shortcut fixtures");
        object link = new ShellLinkInterop.ShellLink();
        try
        {
            var shell = (ShellLinkInterop.IShellLinkW)link;
            shell.SetPath(Environment.ProcessPath!);
            shell.SetArguments(arguments);
            shell.SetWorkingDirectory(root);
            shell.SetShowCmd(3);
            ((IPersistFile)link).Save(shortcut, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }

        byte[] validLink = File.ReadAllBytes(shortcut);
        Require(ItemLauncher.CanRunAsAdministrator(shortcut), "valid shortcut is eligible");
        item.Target = shortcut;
        item.Arguments = "";
        item.WorkingDirectory = "";
        store.Save(settings);

        int requests = 0;
        void CheckStartInfo(ProcessStartInfo info)
        {
            requests++;
            Require(info.FileName == Environment.ProcessPath && info.Arguments == arguments &&
                info.WorkingDirectory == root && info.WindowStyle == ProcessWindowStyle.Maximized &&
                info.UseShellExecute && info.Verb == "runas", "saved shortcut launch attributes");
        }

        var invalidHeader = (byte[])validLink.Clone();
        invalidHeader[0] = 0;
        var unsupportedShow = (byte[])validLink.Clone();
        const int showCommandOffset = 0x3C;
        BinaryPrimitives.WriteInt32LittleEndian(unsupportedShow.AsSpan(showCommandOffset), 2);
        foreach (var (contents, reason) in new[]
        {
            (invalidHeader, "invalid header"),
            (unsupportedShow, "unsupported show command")
        })
        {
            File.WriteAllBytes(shortcut, contents);
            Require(!ItemLauncher.CanRunAsAdministrator(shortcut), reason + " must disable elevation");
            Reject(() => ItemLauncher.Start(item, CheckStartInfo));
            string? error = RunItemService.TryRun(item.Id, store, saved => ItemLauncher.Start(saved, CheckStartInfo));
            Require(error?.Contains("管理者として実行できる EXE またはショートカットを確認できません。") == true &&
                requests == 0, reason + " must report an error without requesting any launch");
        }

        File.WriteAllBytes(shortcut, validLink);
        Require(RunItemService.TryRun(item.Id, store, saved => ItemLauncher.Start(saved, CheckStartInfo)) is null &&
            requests == 1, "saved-ID launch still works after invalid shortcut errors");
    }

    private static void CheckTargets(string root)
    {
        string badExe = Path.Combine(root, "text.exe");
        string document = Path.Combine(root, "text.txt");
        string shortcut = Path.Combine(root, "sample.lnk");
        string exeDirectory = Path.Combine(root, "directory.exe");
        Directory.CreateDirectory(exeDirectory);
        foreach (string path in new[] { badExe, document, shortcut }) File.WriteAllText(path, "fixture");
        ItemLauncher.Start(new Item { Name = "Link", Target = shortcut }, info =>
            Require(info.FileName == shortcut && info.UseShellExecute && info.Verb == "", "normal shortcut open"));

        foreach (string path in new[] { badExe, document, exeDirectory, new Uri(Environment.ProcessPath!).AbsoluteUri,
            "https://example.invalid/script.exe", @"\\fixture\share.exe", Path.Combine(root, "sample.url") })
        {
            Require(!ItemLauncher.CanRunAsAdministrator(path), "ineligible target: " + path);
            Reject(() => ItemLauncher.Start(new Item { Name = "Sample", Target = path, RunAsAdministrator = true },
                _ => throw new Exception("ineligible target was launched")));
        }
        Reject(() => ItemLauncher.Start(new Item { Kind = "Separator", RunAsAdministrator = true }, _ => { }));
        Reject(() => ItemLauncher.Start(new Item { ShellParsingName = "fixture", RunAsAdministrator = true }, _ => { }));

        Require(ItemLauncher.CanRunAsAdministrator(Environment.ProcessPath!), "eligible EXE");
        int reads = 0;
        var link = new ShellLinkTarget(Environment.ProcessPath!, "--from-link \"two words\"", root, ProcessWindowStyle.Maximized);
        ShellLinkTarget ReadShortcut(string path)
        {
            Require(path == shortcut, "shortcut path");
            reads++;
            return link;
        }
        var info = ItemLauncher.CreateElevatedStartInfo("Link", shortcut, "", "", ReadShortcut);
        Require(info.FileName == link.Target && info.Arguments == link.Arguments &&
            info.WorkingDirectory == root && info.WindowStyle == ProcessWindowStyle.Maximized &&
            info.UseShellExecute && info.Verb == "runas", "shortcut settings");

        link = link with { Target = document };
        Reject(() => ItemLauncher.CreateElevatedStartInfo("Link", shortcut, "", "", ReadShortcut));
        Require(reads == 2, "shortcut must be rechecked after its target changes");
        link = link with { Target = Environment.ProcessPath!, Flags = ShellLinkReader.SpecialLaunchFlags };
        Reject(() => ItemLauncher.CreateElevatedStartInfo("Link", shortcut, "", "", ReadShortcut));
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("expected an ineligible target to be rejected");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
