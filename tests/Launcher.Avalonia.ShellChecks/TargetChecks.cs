using Launcher.AvaloniaApp;

internal static class TargetChecks
{
    internal static void Run(string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "target files")).FullName;
        string MakeFile(string name)
        {
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, "");
            return path;
        }

        string exe = MakeFile("test app.exe");
        string link = Path.Combine(folder, "Test shortcut.lnk");
        string url = Path.Combine(folder, "Test internet shortcut.url");
        string linkIcon = Path.Combine(Environment.SystemDirectory, "shell32.dll");
        CreateWindowsShortcut(link, Environment.ProcessPath!, linkIcon);
        File.WriteAllText(url, "[InternetShortcut]\r\nURL=https://example.invalid/\r\n");
        string linkName = CheckShellName(link);
        string urlName = CheckShellName(url);
        Require(ItemRegistration.GetShortcutName(Path.Combine(folder, "missing", "Fallback.URL")) == "Fallback",
            "missing shell item did not use the filename without the extension");
        Require(ItemRegistration.GetShortcutName(new Uri(url).AbsoluteUri) == urlName, "file URI shortcut name");
        string doc = MakeFile("test file.txt");
        var folderWithExtension = Directory.CreateDirectory(Path.Combine(folder, "folder.lnk")).FullName;
        string[] paths = [exe, url, folderWithExtension, link, doc, MakeFile("script.ps1"), MakeFile("script.cmd")];
        const string steam = "steam://rungameid/123";
        const string https = "https://example.invalid/path?q=a%20b&x=y";
        const string custom = "test-handler:open/id";
        var input = ExecutableInput.Parse($"\"{exe}\" \"two words\"", "");
        var direct = ItemLauncher.CreateStartInfo("Test EXE", input.Target, input.Arguments, folder);
        Require(!direct.UseShellExecute && direct.FileName == exe && direct.Arguments == "\"two words\"" &&
            direct.WorkingDirectory == folder, "EXE path, quoted arguments, working directory");

        foreach (string target in paths.Skip(1).Concat([steam, https, custom]))
        {
            var open = ItemLauncher.CreateStartInfo("Shell target", target, null, null);
            Require(open.UseShellExecute && open.FileName == target && open.Arguments.Length == 0 &&
                open.WorkingDirectory.Length == 0, "unchanged target passed to Shell open: " + target);
        }
        var fileUri = ItemLauncher.CreateStartInfo("File URI", new Uri(doc).AbsoluteUri, null, null);
        Require(fileUri.UseShellExecute && fileUri.FileName == doc, "file URI uses the existing file");
        Reject<ArgumentException>(() => ItemLauncher.CreateStartInfo("Invalid", "C:relative.txt", null, null));
        Reject<ArgumentException>(() => ItemLauncher.CreateStartInfo("Invalid", "https://", null, null));
        Reject<ArgumentException>(() => ItemLauncher.CreateStartInfo("Invalid", https, "--argument", null));
        Reject<ArgumentException>(() => ItemLauncher.CreateStartInfo("Invalid", doc, null, folder));
        Reject<FileNotFoundException>(() => ItemLauncher.CreateStartInfo("Missing", Path.Combine(folder, "missing.url"), null, null));

        var group = new Group("Targets");
        var separator = new Item { Kind = "Separator", Order = 9 };
        group.Items.Add(separator);
        var settings = new Settings { Groups = [group], SelectedGroupId = group.Id };
        var store = new SettingsStore(Path.Combine(folder, "settings.json"));
        var additions = ItemRegistration.FromDroppedPaths(paths);
        var uriItem = new Item { Name = "Steam URI", Target = steam };
        Require(additions.Select(item => item.Target).SequenceEqual(paths) &&
            additions[1].Name == urlName && additions[2].Name == "folder.lnk" &&
            additions[3].Name == linkName && ItemRegistration.FromDroppedPaths([link]).Single().Name == linkName,
            "single and multiple drops must share shortcut naming and preserve target order");
        Reject<ArgumentException>(() => ItemRegistration.FromDroppedPaths([url, null, link]));
        Reject<IOException>(() => ItemRegistration.Append(group, additions, () => throw new IOException("Injected save failure")));
        Require(group.Items.SequenceEqual([separator]), "batch left behind after save failure");

        int saves = 0;
        ItemRegistration.Append(group, [.. additions, uriItem], () => { store.Save(settings); saves++; });
        Require(saves == 1, "batch was not saved once");
        additions[1].Name = "User-edited title";
        store.Save(settings);
        var stored = store.LoadExisting();
        Require(stored.SelectedGroupId == group.Id &&
            stored.Groups[0].Items.Single(item => item.Id == additions[1].Id).Name == "User-edited title",
            "reloading replaced the saved display name or selected group");
        Require(stored.Groups.Single().Items.Select(item => item.Order)
            .SequenceEqual(Enumerable.Range(9, paths.Length + 2)), "batch positions");
        foreach (var registered in additions.Append(uriItem))
        {
            var resolved = RunItemService.Resolve(stored, registered.Id);
            Require(resolved.Target == registered.Target, "JumpList item ID resolved a different target");
        }
        ShellFolderChecks.CheckFileIcons(link, linkIcon, url, doc, folder);
        ShellFolderChecks.Run(folder, doc);
        File.Delete(url);
        Require(RunItemService.TryRun(additions[1].Id, store)?.Contains(url, StringComparison.Ordinal) == true,
            "a stale shortcut must report its missing path before launching");
        Console.WriteLine("PASS: target validation, Shell open parameters, batch registration, saved item ID and missing shortcut");
    }

    private static string CheckShellName(string path)
    {
        string? shellName = ItemRegistration.ReadShellDisplayName(path);
        Require(!string.IsNullOrWhiteSpace(shellName) && ItemRegistration.GetShortcutName(path) == shellName,
            "failed to obtain the real Windows Shell display name for " + Path.GetExtension(path));
        Console.WriteLine($"PASS: Windows Shell {Path.GetExtension(path)} name = {shellName}");
        return shellName!;
    }

    private static void CreateWindowsShortcut(string path, string target, string iconPath)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
        try
        {
            dynamic shortcut = shell.CreateShortcut(path);
            try
            {
                shortcut.TargetPath = target;
                shortcut.IconLocation = iconPath + ",0";
                shortcut.Save();
            }
            finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(shortcut); }
        }
        finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(shell); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
}
