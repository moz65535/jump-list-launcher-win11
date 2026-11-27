using System.Runtime.InteropServices;
using Launcher.AvaloniaApp;
using ShellInterop.Core.JumpLists;

internal static class IcoCacheChecks
{
    internal static void Run(string root, string executable)
    {
        string cache = Path.Combine(root, "JumpList-IcoCache");
        var pixels = new byte[32 * 32 * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i + 2] = 96;
            pixels[i + 3] = 128;
        }
        byte[] ico = ShellIcons.BuildIco(pixels);
        var paths = new string[4];
        Parallel.For(0, paths.Length, i => paths[i] = ShellIcons.StoreIco(cache, ico));
        string first = paths[0];
        Require(paths.All(path => path == first) && Directory.GetFiles(cache).SequenceEqual([first]), "concurrent reuse");
        Require(Path.GetFileNameWithoutExtension(first) == Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(ico)),
            "content-addressed file name");
        pixels[2] = 48;
        string changed = ShellIcons.StoreIco(cache, ShellIcons.BuildIco(pixels));
        Require(changed != first && File.ReadAllBytes(first).SequenceEqual(ico), "changed image preserves the old file");
        CheckFrames(first);

        File.WriteAllText(changed, "corrupt");
        try
        {
            ShellIcons.StoreIco(cache, ShellIcons.BuildIco(pixels));
            throw new Exception("A corrupt cached icon was reused.");
        }
        catch (InvalidDataException) { }
        Require(File.ReadAllText(changed) == "corrupt", "corrupt cache was overwritten");

        string text = Path.Combine(root, "jump-list-icon-fixture.txt");
        File.WriteAllText(text, "fixture");
        var item = new Item { Name = "Icon fallback", Target = text };
        var group = new Group("Icon fallback") { Items = [item] };
        var definition = ShellUpdates.CreateDefinition(group, executable);
        string args = "--run-item " + item.Id.ToString("N");
        var targets = new Dictionary<string, (string, string?, ItemIcon?, string?)> { [args] = (text, null, null, null) };
        string blocked = Path.Combine(root, "blocked-cache");
        File.WriteAllText(blocked, "not a directory");
        if (ShellIcons.JumpListLocation(text, null) is null)
        {
            var fallback = ShellUpdates.WithItemIcons(definition, targets, cache).Tasks.Single(task => task?.Arguments == args)!;
            string generated = fallback.IconResourcePath ?? throw new Exception("Missing generated icon.");
            Require(Path.GetDirectoryName(generated) == cache && fallback.IconResourceIndex == 0, "fallback link");
            Require(ShellUpdates.WithItemIcons(definition, targets, cache).Tasks.Single(task => task?.Arguments == args)!.IconResourcePath == generated,
                "repeated resolution reuses the same icon");
            CheckFrames(generated);
            Require(ShellUpdates.WithItemIcons(definition, targets, blocked) == definition, "failed write leaves the default link");
            File.WriteAllText(generated, "damaged");
            Require(ShellUpdates.WithItemIcons(definition, targets, cache) == definition, "damaged cache leaves the default link");
            Console.WriteLine("PASS: text Shell image reaches the fallback cache, including reuse and write/corruption failures");
        }
        else
        {
            Console.WriteLine("SKIP: this system supplies a usable resource path for .txt");
        }

        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        targets[args] = (explorer, null, null, null);
        var existing = ShellUpdates.WithItemIcons(definition, targets, blocked).Tasks.Single(task => task?.Arguments == args);
        Require(existing?.IconResourcePath == explorer && existing.IconResourceIndex == 0, "existing executable location wins");
        targets[args] = (text, null, new ItemIcon(first), null);
        var custom = ShellUpdates.WithItemIcons(definition, targets, blocked).Tasks.Single(task => task?.Arguments == args);
        Require(custom?.IconResourcePath == first && custom.IconResourceIndex == 0, "custom resource wins");
        targets[args] = (Path.Combine(root, "nonexistent.txt"), null, null, null);
        Require(ShellUpdates.WithItemIcons(definition, targets, cache) == definition, "missing image leaves the default link");
        Console.WriteLine("PASS: 7 ICO frames, concurrent deduplication, changed content, priority and default fallback");
    }

    private static void CheckFrames(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        int[] sizes = [16, 24, 32, 48, 64, 128, 256];
        Require(reader.ReadUInt16() == 0 && reader.ReadUInt16() == 1 && reader.ReadUInt16() == sizes.Length, "directory header");
        int nextOffset = 6 + 16 * sizes.Length;
        foreach (int size in sizes)
        {
            int dimension = size == 256 ? 0 : size;
            Require(reader.ReadByte() == dimension && reader.ReadByte() == dimension &&
                reader.ReadUInt16() == 0 && reader.ReadUInt16() == 1 && reader.ReadUInt16() == 32, "frame directory: " + size);
            int length = reader.ReadInt32();
            int offset = reader.ReadInt32();
            Require(offset == nextOffset && length == 40 + size * (4 * size + 4 * ((size + 31) / 32)), "frame extent: " + size);
            long directoryPosition = reader.BaseStream.Position;
            reader.BaseStream.Position = offset;
            byte[] frame = reader.ReadBytes(length);
            reader.BaseStream.Position = directoryPosition;
            Require(frame.Length == length && BitConverter.ToInt32(frame, 0) == 40 &&
                BitConverter.ToInt32(frame, 4) == size && BitConverter.ToInt32(frame, 8) == size * 2 &&
                Enumerable.Range(0, size * size).Any(i => frame[43 + i * 4] != 0), "DIB and visible alpha: " + size);
            nint icon = CreateIconFromResourceEx(frame, (uint)length, true, 0x30000, size, size, 0);
            Require(icon != 0, "Windows frame decode: " + size);
            DestroyIcon(icon);
            nextOffset += length;
        }
        Require(nextOffset == reader.BaseStream.Length, "ICO length");
    }

    private static void Require(bool condition, string scenario)
    {
        if (!condition) throw new InvalidOperationException("JumpList ICO test failed: " + scenario);
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint CreateIconFromResourceEx(byte[] data, uint length, bool isIcon, uint version, int width, int height, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DestroyIcon(nint icon);
}
