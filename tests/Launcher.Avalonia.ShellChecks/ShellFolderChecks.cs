using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Launcher.AvaloniaApp;
using ShellInterop.Core.JumpLists;

internal static class ShellFolderChecks
{
    internal static void Run(string directory, string file)
    {
        using var com = new ShellIcons.ComApartment(0);
        Require(com.Usable, "initialize Windows Shell");
        CheckEmptyOpticalDrive();
        CheckNetworkRoots(directory);
        Require(!ShellFolder.IsSupported("shell:AppsFolder") && !ShellFolder.IsSupported("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}\\child"),
            "unapproved Shell expression accepted");

        var targets = new (string Label, string[] Ids)[]
        {
            ("This PC", ["20D04FE0-3AEA-1069-A2D8-08002B30309D"]),
            ("Recycle Bin", ["645FF040-5081-101B-9F08-00AA002F954E"]),
            ("Control Panel", ["26EE0668-A00A-44D7-9371-BEB064C98683", "21EC2020-3AEA-1069-A2DD-08002B30309D"]),
            ("Network", ["F02C1A0D-BE21-4350-88B0-7367FC96EF3C"]),
            ("Libraries", ["031E4825-7B94-4DC3-B131-E946B44C8DD5"]),
            ("Home", ["F874310E-B6B7-47DC-BC84-B9E6B38F5903", "679F85CB-0220-4080-B29B-5540CC05AAB6"]),
            ("Gallery", ["E88865EA-0E1C-4E20-9AA6-EDCD0212C87C"])
        };
        var group = new Group("Namespace fixture");
        var store = new SettingsStore(Path.Combine(directory, "namespace.json"));
        var settings = new Settings { Groups = [group], SelectedGroupId = group.Id };

        foreach (var (label, ids) in targets)
        {
            foreach (string id in ids)
            {
                string parsingName = "::{" + id + "}";
                if (!ShellFolder.TryResolve(parsingName, out nint pidl))
                {
                    Console.WriteLine($"UNAVAILABLE: {label} {parsingName}");
                    continue;
                }
                try
                {
                    string? canonical = ShellFolder.GetName(pidl, 0x80028000);
                    byte[] cida = CreateDrop(pidl);
                    if (!ShellFolder.IsSupported(canonical))
                    {
                        Console.WriteLine($"UNSUPPORTED CANONICAL: {label} {parsingName} -> {canonical}");
                        continue;
                    }
                    var item = ShellFolder.ReadDrop(cida, null, allowFileOnly: false).Single();
                    Require(item.Target == "" && item.ShellParsingName == canonical && !string.IsNullOrWhiteSpace(item.Name),
                        "CIDA did not preserve a supported virtual target");
                    string initialName = item.Name;
                    item.Name += " (edited)";
                    ItemRegistration.Append(group, [item], () => store.Save(settings));
                    Item restored = RunItemService.Resolve(store.LoadExisting(), item.Id);
                    Require(restored.Name == item.Name && restored.ShellParsingName == canonical && restored.Target == "",
                        "Shell target/name lost on reload");
                    Require(ShellFolder.TryResolve(restored.ShellParsingName, out nint parsed), "reloaded Shell target cannot resolve");
                    Marshal.FreeCoTaskMem(parsed);
                    var pixels = ShellIcons.ReadPixels("", restored.ShellParsingName);
                    Console.WriteLine($"CIDA/RELOAD PASS; ICON {(HasIcon(pixels) ? "PASS" : "FALLBACK")}: {label} [{initialName}] {canonical}");

                    if (label == "This PC")
                    {
                        Require(HasIcon(pixels), "This PC icon");
                        Require(SHParseDisplayName(file, 0, out nint filePidl, 0, out _) >= 0 && filePidl != 0, "file PIDL fixture");
                        try
                        {
                            var mixed = ShellFolder.ReadDrop(CreateDrop(filePidl, pidl), () => throw new Exception("Mixed drop lost Shell data"), true);
                            Require(mixed[0].Target == file && mixed[1].ShellParsingName == canonical, "CIDA mixed order");
                            Reject<IOException>(() => ItemRegistration.Append(group, mixed, () => throw new IOException("fixture")));
                            Require(!group.Items.Contains(mixed[0]) && !group.Items.Contains(mixed[1]), "mixed drop save rollback");
                        }
                        finally { Marshal.FreeCoTaskMem(filePidl); }
                    }

                    // Truncated terminator in a real PIDL; never hand invalid data to ILCombine.
                    Reject<ArgumentException>(() => ShellFolder.ReadDrop(cida[..^1], null, false));
                    BinaryPrimitives.WriteInt32LittleEndian(cida.AsSpan(8), -1);
                    Reject<ArgumentException>(() => ShellFolder.ReadDrop(cida, null, false));
                }
                finally { Marshal.FreeCoTaskMem(pidl); }
            }
        }
        Require(group.Items.Any(i => i.ShellParsingName?.Contains(targets[0].Ids[0], StringComparison.OrdinalIgnoreCase) == true),
            "This PC namespace was not registered");
        group.Items.Add(new Item { Name = "invalid", ShellParsingName = "shell:AppsFolder" });
        store.Save(settings);
        Reject<InvalidDataException>(() => store.LoadExisting());
    }

    private static void CheckEmptyOpticalDrive()
    {
        var drive = DriveInfo.GetDrives().FirstOrDefault(d => d.DriveType == DriveType.CDRom && !d.IsReady);
        if (drive is null)
        {
            Console.WriteLine("SKIP: no empty optical drive");
            return;
        }

        string root = drive.Name;
        var fromPath = ItemRegistration.FromDroppedPaths([root]).Single();
        Require(fromPath.Target == root && fromPath.ShellParsingName is null, "optical drive path registration");
        var launch = ItemLauncher.CreateStartInfo(fromPath.Name, root, null, null);
        Require(launch.UseShellExecute && launch.FileName == root, "optical drive launch routing");
        Reject<IOException>(() => ItemRegistration.FromDroppedPaths([Path.Combine(root, "missing.txt")]));

        int hr = SHParseDisplayName(root, 0, out nint pidl, 0, out _);
        try
        {
            Require(hr >= 0 && pidl != 0, "optical drive PIDL");
            var dropped = ShellFolder.ReadDrop(CreateDrop(pidl),
                () => throw new Exception("CIDA optical drive was lost to CF_HDROP"), allowFileOnly: false).Single();
            Require(dropped.Target == root && dropped.Name == ShellFolder.GetName(pidl, 0) &&
                dropped.Name == fromPath.Name && dropped.ShellParsingName is null, "optical drive Shell drop");
            Require(HasIcon(ShellIcons.ReadPixels(root, null)), "optical drive icon without media");
            Console.WriteLine($"PASS: empty optical drive CIDA, path, launch routing and icon: {dropped.Name}");
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    private static void CheckNetworkRoots(string directory)
    {
        Require(ItemLauncher.IsNetworkRoot(@"\\server") && ItemLauncher.IsNetworkRoot(@"\\server\share\") &&
            !ItemLauncher.IsNetworkRoot(@"\\server\share", includeShare: false) &&
            !ItemLauncher.IsNetworkRoot(@"\\server\share\folder") &&
            !ItemLauncher.IsNetworkRoot(@"\\?\UNC") && !ItemLauncher.IsNetworkRoot(@"\\.\C:"),
            "UNC root validation");

        string unavailableShare = @"\\localhost\JLL-test-" + Guid.NewGuid().ToString("N");
        var shareItem = ItemRegistration.FromDroppedPath(unavailableShare, "Unavailable share");
        Require(shareItem.Target == unavailableShare && shareItem.Name == "Unavailable share",
            "UNC share drop must not require access");
        Reject<IOException>(() => ItemLauncher.CreateStartInfo(shareItem.Name, shareItem.Target, null, null));
        var shareIcon = ShellIcons.ReadPixels(unavailableShare, null);
        var computerIcon = ShellIcons.ReadPixels(@"\\localhost", null);
        Require(HasIcon(shareIcon) && HasIcon(computerIcon) && !shareIcon!.SequenceEqual(computerIcon!),
            "unavailable UNC share and computer must have distinct Shell icons");
        var shareResource = ShellIcons.JumpListLocation(unavailableShare, null);
        var computerResource = ShellIcons.JumpListLocation(@"\\localhost", null);
        Require(shareResource is not null && computerResource is not null && shareResource != computerResource,
            "UNC icons should have distinct local resources for JumpList");

        const string computer = @"\\localhost";
        var computerItem = ReadLinkDrop(computer);
        Require(computerItem.Target == computer && computerItem.ShellParsingName is null &&
            !string.IsNullOrWhiteSpace(computerItem.Name), "UNC computer registration");

        var group = new Group("Network fixture");
        var store = new SettingsStore(Path.Combine(directory, "network.json"));
        var settings = new Settings { Groups = [group] };
        ItemRegistration.Append(group, [computerItem], () => store.Save(settings));
        var saved = RunItemService.Resolve(store.LoadExisting(), computerItem.Id);
        var launch = ItemLauncher.CreateStartInfo(saved.Name, saved.Target, null, null);
        Require(launch.UseShellExecute && launch.FileName == computer, "UNC computer launch routing");
        Console.WriteLine("PASS: UNC computer CIDA with link effect, persistence and Shell launch routing");

        static Item ReadLinkDrop(string path)
        {
            int hr = SHParseDisplayName(path, 0, out nint pidl, 0, out _);
            try
            {
                Require(hr >= 0 && pidl != 0, "network root PIDL");
                return ShellFolder.ReadDrop(CreateDrop(pidl), null, allowFileOnly: false).Single();
            }
            finally { Marshal.FreeCoTaskMem(pidl); }
        }
    }

    internal static void CheckFileIcons(string link, string linkIcon, string url, string document, string directory)
    {
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        foreach (string path in new[] { explorer, link, url, document, directory })
            Require(HasIcon(ShellIcons.ReadPixels(path, null)), "missing Shell icon: " + Path.GetFileName(path));
        Require(ShellIcons.JumpListLocation(link, null) == (linkIcon, 0), "custom .lnk icon resource");
        Require(ShellIcons.ReadPixels(Path.Combine(directory, "not-present.exe"), null) is null, "missing file icon fallback");
        Require(ShellIcons.ReadPixels("steam://rungameid/123", null) is null, "bare URI icon fallback");

        File.WriteAllText(url, $"[InternetShortcut]\r\nURL=steam://rungameid/123\r\nIconFile={explorer}\r\nIconIndex=0\r\n");
        var customPixels = ShellIcons.ReadPixels(url, null);
        Require(HasIcon(customPixels) && ShellIcons.JumpListLocation(url, null) == (explorer, 0), "Steam URL icon resource");
        File.WriteAllText(url, $"[InternetShortcut]\r\nURL=steam://rungameid/123\r\nIconFile={explorer}\r\nIconIndex=999999\r\n");
        var invalidPixels = ShellIcons.ReadPixels(url, null);
        Require(invalidPixels is null || !customPixels!.SequenceEqual(invalidPixels), "invalid icon resource did not fall back");
        File.WriteAllText(url, $"[InternetShortcut]\r\nURL=steam://rungameid/123\r\nIconFile={explorer}\r\nIconIndex=0\r\n");
        var item = new Item { Name = "Steam fixture", Target = url };
        string executable = Environment.ProcessPath!;
        var definition = ShellUpdates.CreateDefinition(new Group("fixture") { Items = [item] }, executable);
        string args = "--run-item " + item.Id.ToString("N");
        var updated = ShellUpdates.WithItemIcons(definition, new Dictionary<string, (string, string?, ItemIcon?, string?)> { [args] = (item.Target, null, null, null) });
        var task = updated.Tasks.Last()!;
        Require(task.Arguments == args && task.ApplicationPath == executable &&
            task.IconResourcePath == explorer && task.IconResourceIndex == 0 && updated.Tasks[0] == definition.Tasks[0],
            "icon update changed execution routing or fixed entries");
        Console.WriteLine("PASS: Windows file icons, Steam URL resource/fallback and JumpList icon metadata (no publishing)");
    }

    private static bool HasIcon(byte[]? pixels) =>
        pixels is { Length: ShellIcons.PixelSize * ShellIcons.PixelSize * 4 } &&
        Enumerable.Range(0, pixels.Length / 4).Any(i => pixels[4 * i + 3] != 0);

    private static byte[] CreateDrop(params nint[] pidls)
    {
        int header = 4 + (pidls.Length + 1) * 4;
        var result = new byte[header + 2 + pidls.Sum(p => checked((int)ILGetSize(p)))];
        BinaryPrimitives.WriteInt32LittleEndian(result, pidls.Length);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), header); // empty desktop parent
        int offset = header + 2;
        for (int i = 0; i < pidls.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(8 + 4 * i), offset);
            int size = checked((int)ILGetSize(pidls[i]));
            Marshal.Copy(pidls[i], result, offset, size);
            offset += size;
        }
        return result;
    }

    private static void Require(bool condition, string failure)
    {
        if (!condition) throw new Exception(failure);
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern uint ILGetSize(nint pidl);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, nint bindContext, out nint pidl, uint input, out uint output);
}
