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
        string link = MakeFile("app.lnk");
        string url = MakeFile("game.url");
        string doc = MakeFile("test file.txt");
        var folderWithExtension = Directory.CreateDirectory(Path.Combine(folder, "folder.exe")).FullName;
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
            additions[1].Name == "game.url" && additions[2].Name == "folder.exe", "drop order and names");
        Reject<ArgumentException>(() => ItemRegistration.FromDroppedPaths([url, null, link]));
        Reject<IOException>(() => ItemRegistration.Append(group, additions, () => throw new IOException("Injected save failure")));
        Require(group.Items.SequenceEqual([separator]), "batch left behind after save failure");

        int saves = 0;
        ItemRegistration.Append(group, [.. additions, uriItem], () => { store.Save(settings); saves++; });
        var stored = store.LoadExisting();
        Require(saves == 1 && stored.SelectedGroupId == group.Id, "batch was not saved once");
        Require(stored.Groups.Single().Items.Select(item => item.Order)
            .SequenceEqual(Enumerable.Range(9, paths.Length + 2)), "batch positions");
        foreach (var registered in additions.Append(uriItem))
        {
            var resolved = RunItemService.Resolve(stored, registered.Id);
            Require(resolved.Target == registered.Target, "JumpList item ID resolved a different target");
        }
        File.Delete(url);
        Require(RunItemService.TryRun(additions[1].Id, store)?.Contains(url, StringComparison.Ordinal) == true,
            "a stale shortcut must report its missing path before launching");
        Console.WriteLine("PASS: target validation, Shell open parameters, batch registration, saved item ID and missing shortcut");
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
