#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST
using Launcher.AvaloniaApp;
using System.Text.Json.Nodes;

internal static class ThemeSettingsChecks
{
    internal static void Run()
    {
        var root = Directory.CreateTempSubdirectory("jll-theme-settings-");
        try
        {
            string path = Path.Combine(root.FullName, "settings.json");
            var store = new SettingsStore(path);
            var settings = store.Load();
            settings.EmojiPalette = ["🛠️", "◆"];
            store.Save(settings);
            var original = Read();

            foreach (string? value in new[] { null, "\"FutureTheme\"", "null", "1", "true", "{\"future\":[1]}" })
            {
                var fixture = original.DeepClone().AsObject();
                if (value is null) fixture.Remove("Theme");
                else fixture["Theme"] = JsonNode.Parse(value);
                File.WriteAllText(path, fixture.ToJsonString());
                settings = store.Load();
                Check(settings.Theme == LauncherTheme.System, "missing or unknown theme falls back to System");
                Check(settings.EmojiPalette!.SequenceEqual(["🛠️", "◆"]), "fallback preserves the palette");
                store.Save(settings);
                Check(JsonNode.DeepEquals(original, Read()), "fallback preserves all other settings");
            }

            foreach (var theme in new[] { LauncherTheme.Light, LauncherTheme.Dark, LauncherTheme.System })
            {
                settings.SaveTheme(theme, () => store.Save(settings));
                var expected = original.DeepClone().AsObject();
                expected["Theme"] = theme.ToString();
                Check(JsonNode.DeepEquals(expected, Read()) && store.Load().Theme == theme,
                    "theme round trip preserves the palette and other settings");
            }

            var failedSave = new IOException("simulated save failure");
            try
            {
                settings.SaveTheme(LauncherTheme.Dark, () => throw failedSave);
                throw new InvalidOperationException("theme save failure was lost");
            }
            catch (IOException ex) when (ReferenceEquals(ex, failedSave)) { }
            Check(settings.Theme == LauncherTheme.System && JsonNode.DeepEquals(original, Read()),
                "failed save keeps the committed in-memory and on-disk theme");

            settings.EmojiPalette = ["📁"];
            store.Save(settings);
            var reloaded = store.Load();
            Check(reloaded.Theme == LauncherTheme.System && reloaded.EmojiPalette!.SequenceEqual(["📁"]),
                "palette save after failed theme save keeps the committed theme");
            Console.WriteLine("PASS: theme settings round trips, fallback, save failure and palette independence");

            JsonObject Read() => JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        }
        finally { root.Delete(recursive: true); }
    }

    private static void Check(bool passed, string scenario)
    {
        if (!passed) throw new InvalidOperationException(scenario);
    }
}
#endif
