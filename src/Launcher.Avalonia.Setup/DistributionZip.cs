using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Launcher.AvaloniaApp;

internal static class DistributionZip
{
    internal static readonly string[] Required =
    [
        "Launcher.Avalonia.exe", "Launcher.Avalonia.dll", "Launcher.Avalonia.deps.json",
        "Launcher.Avalonia.runtimeconfig.json", "ShellInterop.Core.dll", "ShellInterop.JumpList.dll",
        "Avalonia.Base.dll", "Avalonia.Desktop.dll", "Avalonia.Win32.dll", "Avalonia.Skia.dll",
        "libSkiaSharp.dll", "libHarfBuzzSharp.dll", "av_libglesv2.dll"
    ];
    private const long Limit = 256L * 1024 * 1024;
    internal static bool FileName(string name) => name.Length is > 0 and <= 120 &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') &&
        char.IsAsciiLetterOrDigit(name[0]) && char.IsAsciiLetterOrDigit(name[^1]) &&
        name.Split('.')[0].ToUpperInvariant() is not ("CON" or "PRN" or "AUX" or "NUL" or
            "COM0" or "COM1" or "COM2" or "COM3" or "COM4" or "COM5" or "COM6" or "COM7" or "COM8" or "COM9" or
            "LPT0" or "LPT1" or "LPT2" or "LPT3" or "LPT4" or "LPT5" or "LPT6" or "LPT7" or "LPT8" or "LPT9");

    internal static bool AppFile(string name) => FileName(name) &&
        (name.EndsWith(".dll", StringComparison.Ordinal) || name is
            "Launcher.Avalonia.exe" or "Launcher.Avalonia.deps.json" or "Launcher.Avalonia.runtimeconfig.json" or "ShellInterop.JumpList.xml");

    internal static SortedDictionary<string, string> Stage(string zip, string target)
    {
        using var input = new FileStream(zip, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > Limit) throw new InvalidDataException("Distribution ZIP is too large.");
        using var archive = new ZipArchive(input, ZipArchiveMode.Read);
        if (archive.Entries.Count > 256 || archive.Entries.Sum(e => e.Length) > Limit)
            throw new InvalidDataException("Unexpected ZIP size or entry count.");
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            var parts = entry.FullName.Split('/');
            int attributes = entry.ExternalAttributes;
            int unixType = (attributes >> 16) & 0xf000;
            if (parts.Any(p => !FileName(p)) || unixType is not (0 or 0x8000) ||
                (attributes & (int)(FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0 ||
                !entries.TryAdd(entry.FullName, entry) ||
                !(entry.FullName is "app-manifest.json" or "SETUP.txt" ||
                  parts is ["app", var app] && AppFile(app) ||
                  parts is ["setup", var setup] && (setup.EndsWith(".dll", StringComparison.Ordinal) ||
                    setup is "Launcher.Avalonia.Setup.exe" or "Launcher.Avalonia.Setup.deps.json" or "Launcher.Avalonia.Setup.runtimeconfig.json") ||
                  parts is ["licenses", var notice] && notice.EndsWith(".txt", StringComparison.Ordinal)))
                throw new InvalidDataException("Unsupported or duplicate ZIP entry: " + entry.FullName);
        }
        if (!entries.TryGetValue("app-manifest.json", out var manifest) || manifest.Length > 32768)
            throw new InvalidDataException("App manifest is missing or oversized.");
        using var manifestStream = manifest.Open();
        using var data = JsonDocument.Parse(manifestStream, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in data.RootElement.EnumerateObject())
        {
            var hash = item.Value.GetString();
            if (!AppFile(item.Name) || hash is not { Length: 64 } || hash.Any(c => !char.IsAsciiHexDigitUpper(c)))
                throw new InvalidDataException("Invalid app manifest entry.");
            hashes.Add(item.Name, hash);
        }
        if (hashes.Count != entries.Keys.Count(name => name.StartsWith("app/", StringComparison.Ordinal)) ||
            Required.Any(name => !hashes.ContainsKey(name)))
            throw new InvalidDataException("Missing or unexpected app files.");
        foreach (var (name, hash) in hashes)
        {
            if (!entries.TryGetValue("app/" + name, out var entry) || entry.FullName != "app/" + name || entry.Length == 0)
                throw new InvalidDataException("App manifest does not match ZIP.");
            using var content = entry.Open();
            string path = Path.Combine(target, name);
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                long written = 0;
                Span<byte> buffer = new byte[32768];
                int count;
                while ((count = content.Read(buffer)) > 0)
                {
                    if ((written += count) > entry.Length) throw new InvalidDataException("Invalid ZIP entry size.");
                    file.Write(buffer[..count]);
                }
                if (written != entry.Length) throw new InvalidDataException("Truncated ZIP entry.");
                file.Flush(true);
            }
            if (GeneralShellSetup.ReadIdentity(path, false).ContentHash != hash)
                throw new InvalidDataException("Package hash mismatch: " + name);
        }
        using var config = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(target, "Launcher.Avalonia.runtimeconfig.json")));
        var options = config.RootElement.GetProperty("runtimeOptions");
        var framework = options.GetProperty("framework");
        using var deps = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(target, "Launcher.Avalonia.deps.json")));
        string? rid = deps.RootElement.GetProperty("runtimeTarget").GetProperty("name").GetString();
        if (rid?.EndsWith("/win-x64", StringComparison.Ordinal) != true)
            throw new InvalidDataException("Expected Windows x64 target dependencies.");
        var expected = new HashSet<string>(StringComparer.Ordinal)
        {
            "Launcher.Avalonia.exe", "Launcher.Avalonia.deps.json", "Launcher.Avalonia.runtimeconfig.json"
        };
        foreach (var library in deps.RootElement.GetProperty("targets").GetProperty(rid).EnumerateObject())
        {
            foreach (var section in new[] { "runtime", "native", "resources" })
            {
                if (!library.Value.TryGetProperty(section, out var assets)) continue;
                foreach (var asset in assets.EnumerateObject())
                {
                    string name = Path.GetFileName(asset.Name);
                    if (!AppFile(name) || !hashes.ContainsKey(name))
                        throw new InvalidDataException("Missing or invalid runtime asset.");
                    expected.Add(name);
                    if (section == "native") RequireX64(Path.Combine(target, name));
                }
            }
        }
        // The dependency additionally publishes its XML API documentation.
        if (hashes.ContainsKey("ShellInterop.JumpList.xml")) expected.Add("ShellInterop.JumpList.xml");
        if (!expected.SetEquals(hashes.Keys))
            throw new InvalidDataException("App contents do not match the runtime dependency list.");
        RequireX64(Path.Combine(target, "Launcher.Avalonia.exe"));
        if (options.TryGetProperty("includedFrameworks", out _) || options.TryGetProperty("frameworks", out _) ||
            options.GetProperty("tfm").GetString() != "net10.0" || framework.GetProperty("name").GetString() != "Microsoft.NETCore.App" ||
            framework.GetProperty("version").GetString() != "10.0.0")
            throw new InvalidDataException("Expected the Windows x64 framework-dependent .NET 10 app.");
        return hashes;
    }

    private static void RequireX64(string path)
    {
        using var image = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(path));
        if (image.PEHeaders.CoffHeader.Machine != System.Reflection.PortableExecutable.Machine.Amd64)
            throw new InvalidDataException("Expected an x64 binary: " + Path.GetFileName(path));
    }
}
