using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Launcher.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string directory = Path.Combine(IpcIntegrationTests.Root, "artifacts", "test-data", Guid.NewGuid().ToString("N"));
    private readonly List<string> logs = [];
    private JsonSettingsStore Store => new(directory, logs.Add);
    private string FilePath => Path.Combine(directory, "settings.json");
    private static string Json(LauncherSettings settings) => JsonSerializer.Serialize(settings, JsonSettingsStore.JsonOptions);
    private void Write(string json)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(FilePath, json, new UTF8Encoding(false));
    }
    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }

    [Fact]
    public void DefaultsAreSafeAndKeepShortcutInformation()
    {
        var item = M2Settings.Create().Items[0] with { Icon = new(), TargetType = TargetType.Shortcut, Target = @"C:\old.lnk", SourceShortcutPath = @"C:\source.lnk" };
        Assert.True(item.Enabled);
        Assert.Equal("", item.Arguments);
        Assert.False(item.RunAsAdministrator);
        Assert.Equal(LaunchWindowState.Normal, item.WindowState);
        Assert.Equal(ShortcutMode.Reference, item.ShortcutMode);
        Assert.Equal(IconMode.Auto, item.Icon.Mode);
        var app = new AppSettings();
        Assert.False(app.StartAtSignIn);
        Assert.False(app.StartMinimized);
        Assert.Equal(CloseBehavior.Exit, app.CloseBehavior);
        var settings = M2Settings.Create() with { Items = [item, item with { Id = Guid.NewGuid(), ShortcutMode = ShortcutMode.Import }] };
        Assert.True(Store.Save(settings).Success);
        Assert.Equal(Json(settings), Json(Store.Load().Settings!));
        Assert.Equal(settings.Items[0].Target, settings.Items[1].Target);
    }

    [Theory]
    [InlineData(TargetType.Executable)]
    [InlineData(TargetType.Shortcut)]
    [InlineData(TargetType.InternetShortcut)]
    [InlineData(TargetType.Uri)]
    [InlineData(TargetType.Folder)]
    [InlineData(TargetType.KnownFolder)]
    [InlineData(TargetType.ShellItem)]
    public void RoundTripPreservesGuidsJapanesePathsUrisAndQuotedArguments(TargetType type)
    {
        var original = M2Settings.Create(1);
        var item = original.Items[0] with
        {
            Name = "日本語の名前", TargetType = type, Target = type == TargetType.Uri ? "steam://rungameid/123" : @"C:\日本語\a b.exe",
            Arguments = "--name \"日本語 a\"", Description = null, WorkingDirectory = "",
            WindowState = LaunchWindowState.Maximized, ShortcutMode = ShortcutMode.Import,
            Icon = new() { Mode = IconMode.Resource, Path = @"C:\日本語\icon.dll", ResourceIndex = -12 },
            SourceShortcutPath = @"C:\日本語\元.lnk", RunAsAdministrator = true
        };
        var settings = original with { Items = [item] };
        Assert.True(Store.Save(settings).Success);
        var bytes = File.ReadAllBytes(FilePath);
        Assert.False(bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }));
        var json = Encoding.UTF8.GetString(bytes);
        Assert.Contains("日本語の名前", json);
        Assert.Contains($"\"targetType\": \"{type}\"", json);
        Assert.Contains("\"windowState\": \"Maximized\"", json);
        var loaded = Store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, loaded.Status);
        Assert.Equal(Json(settings), Json(loaded.Settings!));
    }

    [Theory]
    [InlineData(IconMode.Auto, null)]
    [InlineData(IconMode.File, "C:\\icons\\a.ico")]
    [InlineData(IconMode.Resource, "C:\\missing.dll")]
    public void IconsAreValuesAndFilesNeedNotExist(IconMode mode, string? path)
    {
        var settings = M2Settings.Create();
        settings = settings with { Items = [settings.Items[0] with { Icon = new() { Mode = mode, Path = path, ResourceIndex = -100 } }] };
        Assert.True(Store.Save(settings).Success);
        Assert.Equal(settings.Items[0].Icon, Store.Load().Settings!.Items[0].Icon);
    }

    [Fact]
    public void MissingCreatesNothingAndFirstSaveLeavesNoTemporaryFile()
    {
        Assert.Equal(SettingsLoadStatus.Missing, Store.Load().Status);
        Assert.False(Directory.Exists(directory));
        Assert.True(Store.Save(M2Settings.Create()).Success);
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public void ReplacementKeepsPreviousValidGeneration()
    {
        var first = M2Settings.Create();
        var second = first with { ActiveGroupId = M2Settings.SecondGroupId };
        Assert.True(Store.Save(first).Success);
        Assert.True(Store.Save(second).Success);
        Assert.Equal(Json(first), File.ReadAllText(Store.BackupPath));
        Assert.Equal(Json(second), Json(Store.Load().Settings!));
        Assert.True(Store.Save(first).Success);
        Assert.Equal(Json(second), File.ReadAllText(Store.BackupPath));
    }

    [Theory]
    [InlineData("syntax", SettingsLoadStatus.InvalidJson)]
    [InlineData("version", SettingsLoadStatus.UnsupportedVersion)]
    [InlineData("versionType", SettingsLoadStatus.InvalidData)]
    [InlineData("missingRoot", SettingsLoadStatus.MissingRequired)]
    [InlineData("missingItem", SettingsLoadStatus.MissingRequired)]
    [InlineData("unknownEnum", SettingsLoadStatus.InvalidData)]
    [InlineData("numericEnum", SettingsLoadStatus.InvalidData)]
    [InlineData("unknownField", SettingsLoadStatus.InvalidData)]
    [InlineData("duplicateProperty", SettingsLoadStatus.InvalidData)]
    [InlineData("nullRoot", SettingsLoadStatus.InvalidData)]
    [InlineData("nullGroups", SettingsLoadStatus.InvalidData)]
    [InlineData("nullItems", SettingsLoadStatus.InvalidData)]
    [InlineData("nullGroup", SettingsLoadStatus.InvalidData)]
    [InlineData("nullItem", SettingsLoadStatus.InvalidData)]
    [InlineData("nullApp", SettingsLoadStatus.InvalidData)]
    [InlineData("nullIcon", SettingsLoadStatus.InvalidData)]
    [InlineData("duplicateGroup", SettingsLoadStatus.InvalidData)]
    [InlineData("duplicateItem", SettingsLoadStatus.InvalidData)]
    [InlineData("orphan", SettingsLoadStatus.InvalidData)]
    [InlineData("activeMissing", SettingsLoadStatus.InvalidData)]
    [InlineData("activeDisabled", SettingsLoadStatus.InvalidData)]
    [InlineData("emptyId", SettingsLoadStatus.InvalidData)]
    [InlineData("blankName", SettingsLoadStatus.InvalidData)]
    [InlineData("blankTarget", SettingsLoadStatus.InvalidData)]
    [InlineData("nullArguments", SettingsLoadStatus.InvalidData)]
    [InlineData("negativeOrder", SettingsLoadStatus.InvalidData)]
    [InlineData("fractionalOrder", SettingsLoadStatus.InvalidData)]
    [InlineData("overflowOrder", SettingsLoadStatus.InvalidData)]
    public void InvalidDataHasStructuredErrorsAndNeverOverwritesPrimaryOrBackup(string kind, SettingsLoadStatus expected)
    {
        Assert.True(Store.Save(M2Settings.Create()).Success);
        Assert.True(Store.Save(M2Settings.Create(1)).Success);
        var backup = File.ReadAllBytes(Store.BackupPath);
        var node = JsonNode.Parse(Json(M2Settings.Create()))!;
        string? replacement = null;
        switch (kind)
        {
            case "syntax": replacement = "{broken"; break;
            case "version": node["schemaVersion"] = 99; break;
            case "versionType": node["schemaVersion"] = "1"; break;
            case "missingRoot": node.AsObject().Remove("groups"); break;
            case "missingItem": node["items"]![0]!.AsObject().Remove("id"); break;
            case "unknownEnum": node["items"]![0]!["targetType"] = "Future"; break;
            case "numericEnum": node["items"]![0]!["targetType"] = 0; break;
            case "unknownField": node["future"] = 1; break;
            case "duplicateProperty": replacement = Json(M2Settings.Create()).Replace("\"schemaVersion\": 1", "\"schemaVersion\": 1, \"schemaVersion\": 1"); break;
            case "nullRoot": replacement = "null"; break;
            case "nullGroups": node["groups"] = null; break;
            case "nullItems": node["items"] = null; break;
            case "nullGroup": node["groups"]![0] = null; break;
            case "nullItem": node["items"]![0] = null; break;
            case "nullApp": node["appSettings"] = null; break;
            case "nullIcon": node["items"]![0]!["icon"] = null; break;
            case "duplicateGroup": node["groups"]![1]!["id"] = node["groups"]![0]!["id"]!.DeepClone(); break;
            case "duplicateItem": node["items"]![1]!["id"] = node["items"]![0]!["id"]!.DeepClone(); break;
            case "orphan": node["items"]![0]!["groupId"] = Guid.NewGuid(); break;
            case "activeMissing": node["activeGroupId"] = Guid.NewGuid(); break;
            case "activeDisabled": node["groups"]![0]!["enabled"] = false; break;
            case "emptyId": node["items"]![0]!["id"] = Guid.Empty; break;
            case "blankName": node["groups"]![0]!["name"] = "  "; break;
            case "blankTarget": node["items"]![0]!["target"] = ""; break;
            case "nullArguments": node["items"]![0]!["arguments"] = null; break;
            case "negativeOrder": node["items"]![0]!["order"] = -1; break;
            case "fractionalOrder": node["groups"]![0]!["order"] = 1.5; break;
            case "overflowOrder": node["groups"]![0]!["order"] = long.MaxValue; break;
        }
        Write(replacement ?? node.ToJsonString());
        var before = File.ReadAllBytes(FilePath);
        var result = Store.LoadOrMigrate();
        Assert.Equal(expected, result.Status);
        Assert.Null(result.Settings);
        Assert.NotEmpty(result.Errors);
        Assert.All(result.Errors, error => { Assert.StartsWith("$", error.Path); Assert.NotEmpty(error.Code); Assert.NotEmpty(error.Message); });
        Assert.NotNull(result.RecoveryCandidate);
        Assert.False(Store.Save(M2Settings.Create()).Success);
        Assert.Equal(before, File.ReadAllBytes(FilePath));
        Assert.Equal(backup, File.ReadAllBytes(Store.BackupPath));
        Assert.Contains(logs, message => message.Contains("Settings load failed"));
    }

    [Theory]
    [InlineData("windowState")]
    [InlineData("shortcutMode")]
    [InlineData("icon")]
    [InlineData("closeBehavior")]
    [InlineData("logLevel")]
    public void AllEnumsRejectUnknownStrings(string field)
    {
        var node = JsonNode.Parse(Json(M2Settings.Create()))!;
        if (field == "icon") node["items"]![0]!["icon"]!["mode"] = "Future";
        else if (field is "closeBehavior" or "logLevel") node["appSettings"]![field] = "Future";
        else node["items"]![0]![field] = "Future";
        Write(node.ToJsonString());
        Assert.Equal(SettingsLoadStatus.InvalidData, Store.Load().Status);
    }

    [Fact]
    public void OnlyBackupIsARecoveryCandidateAndNeverAnAutomaticRestore()
    {
        Assert.True(Store.Save(M2Settings.Create()).Success);
        Assert.True(Store.Save(M2Settings.Create(1)).Success);
        File.Delete(FilePath);
        var result = Store.LoadOrMigrate();
        Assert.Equal(SettingsLoadStatus.InvalidData, result.Status);
        Assert.Equal(M2Settings.FirstGroupId, result.RecoveryCandidate!.ActiveGroupId);
        Assert.False(File.Exists(FilePath));
        Assert.False(Store.Save(M2Settings.Create()).Success);
    }

    [Fact]
    public void ReadIoFailureDoesNotLookLikeMissingOrInitialize()
    {
        Assert.True(Store.Save(M2Settings.Create()).Success);
        using var held = new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(SettingsLoadStatus.IoError, Store.LoadOrMigrate().Status);
        Assert.False(Store.Save(M2Settings.Create(1)).Success);
    }

    [Fact]
    public void FailedAtomicReplacementPreservesLastGoodFileAndCleansTemporary()
    {
        Assert.True(Store.Save(M2Settings.Create()).Success);
        var before = File.ReadAllBytes(FilePath);
        using (var held = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.False(Store.Save(M2Settings.Create(1)).Success); // Read allowed; replacement denied by Windows.
        Assert.Equal(before, File.ReadAllBytes(FilePath));
        Assert.True(Store.Load().Success);
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public async Task ConcurrentStoresSerializeWritesAndLeaveTwoValidGenerations()
    {
        Assert.True(Store.Save(M2Settings.Create()).Success);
        var settings = M2Settings.Create();
        var writes = Enumerable.Range(0, 16).Select(i => Task.Run(() =>
        {
            var store = new JsonSettingsStore(directory, _ => { });
            return store.Save(settings with { Groups = settings.Groups.Select(g => g with { Name = "保存" + i }).ToArray() });
        }));
        Assert.All(await Task.WhenAll(writes), result => Assert.True(result.Success));
        Assert.True(Store.Load().Success);
        Assert.True(JsonSettingsStore.Decode(File.ReadAllBytes(Store.BackupPath)).Success);
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public void OrphanTemporaryIsNeverPromotedAndDoesNotBlockMigration()
    {
        Directory.CreateDirectory(directory);
        var orphan = FilePath + ".interrupted.tmp";
        File.WriteAllText(orphan, "incomplete");
        Assert.True(Store.LoadOrMigrate().Success);
        Assert.Equal("incomplete", File.ReadAllText(orphan));
        Assert.Equal(M2Settings.FirstGroupId, Store.Load().Settings!.ActiveGroupId);
    }

    [Fact]
    public void OversizedFilesCountsAndTextAreRejectedWithoutSaving()
    {
        Write(new string(' ', SettingsValidation.MaximumBytes + 1));
        Assert.Equal(SettingsLoadStatus.TooLarge, Store.Load().Status);
        var valid = M2Settings.Create();
        Assert.NotEmpty(SettingsValidation.Validate(valid with { Groups = Enumerable.Range(0, 1001)
            .Select(i => new LauncherGroup { Id = Guid.NewGuid(), Name = "a", Order = i }).ToArray() }));
        Assert.NotEmpty(SettingsValidation.Validate(valid with { Items = Enumerable.Range(0, 10001)
            .Select(i => valid.Items[0] with { Id = Guid.NewGuid(), Order = i }).ToArray() }));
        Assert.False(Store.Save(valid with { Items = [valid.Items[0] with { Name = new string('a', 32769) }] }).Success);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("{\"group\":0}", 0)]
    [InlineData("{\"group\":1}", 1)]
    public void MigrationPreservesSelectionSamplesOldFileAndStableIds(string? legacy, int expected)
    {
        Directory.CreateDirectory(directory);
        var oldPath = Path.Combine(directory, "state.json");
        if (legacy is not null) File.WriteAllText(oldPath, legacy);
        var first = Store.LoadOrMigrate();
        Assert.True(first.Success);
        Assert.Equal(4, first.Settings!.Items.Count);
        Assert.Equal(expected == 0 ? M2Settings.FirstGroupId : M2Settings.SecondGroupId, first.Settings.ActiveGroupId);
        if (legacy is not null) Assert.Equal(legacy, File.ReadAllText(oldPath));
        var bytes = File.ReadAllBytes(FilePath);
        var again = Store.LoadOrMigrate();
        Assert.Equal(Json(first.Settings), Json(again.Settings!));
        Assert.Equal(bytes, File.ReadAllBytes(FilePath));
        Assert.False(File.Exists(Store.BackupPath)); // Second migration did not save again.
    }

    [Fact]
    public void NewSettingsTakePrecedenceEvenOverBrokenLegacy()
    {
        Assert.True(Store.Save(M2Settings.Create(1)).Success);
        File.WriteAllText(Path.Combine(directory, "state.json"), "broken");
        Assert.Equal(M2Settings.SecondGroupId, Store.LoadOrMigrate().Settings!.ActiveGroupId);
    }

    [Theory]
    [InlineData("broken")]
    [InlineData("{}")]
    [InlineData("{\"group\":2}")]
    [InlineData("{\"group\":\"1\"}")]
    [InlineData("{\"group\":1,\"unknown\":1}")]
    [InlineData("{\"group\":0,\"group\":1}")]
    public void InvalidLegacyIsProtectedWithoutManufacturingDefaults(string legacy)
    {
        Directory.CreateDirectory(directory);
        var oldPath = Path.Combine(directory, "state.json");
        File.WriteAllText(oldPath, legacy);
        Assert.Equal(SettingsLoadStatus.MigrationError, Store.LoadOrMigrate().Status);
        Assert.False(File.Exists(FilePath));
        Assert.Equal(legacy, File.ReadAllText(oldPath));
    }

    [Fact]
    public void FirstWriteAndMigrationFailureCanRetryWithoutLegacyChanges()
    {
        // A file in place of the directory causes an actual write failure.
        Directory.CreateDirectory(directory);
        var blockedDirectory = Path.Combine(directory, "blocked");
        File.WriteAllText(blockedDirectory, "preserve");
        var blocked = new JsonSettingsStore(blockedDirectory, logs.Add);
        Assert.False(blocked.Save(M2Settings.Create()).Success);
        Assert.Equal(SettingsLoadStatus.MigrationError, blocked.LoadOrMigrate().Status);
        Assert.Equal("preserve", File.ReadAllText(blockedDirectory));
        File.Delete(blockedDirectory);
        Assert.True(blocked.LoadOrMigrate().Success);
    }

    [Fact]
    public async Task ConcurrentMigrationCreatesOneStableSettingsFile()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            new JsonSettingsStore(directory, _ => { }).LoadOrMigrate())));
        Assert.All(results, result => Assert.True(result.Success));
        Assert.Single(results.Select(result => Json(result.Settings!)).Distinct());
        Assert.False(File.Exists(Store.BackupPath));
    }

    [Fact]
    public void InvalidInMemoryEnumsAndSerializedSizeAreRejectedBeforeMutation()
    {
        var valid = M2Settings.Create();
        var invalid = valid.Items[0] with { TargetType = (TargetType)99, WindowState = (LaunchWindowState)99,
            ShortcutMode = (ShortcutMode)99, Icon = new() { Mode = (IconMode)99 } };
        Assert.Equal(4, SettingsValidation.Validate(valid with { Items = [invalid] }).Count);
        Assert.False(Store.Save(valid with { Items = [invalid] }).Success);
        Assert.False(Directory.Exists(directory));
        var large = valid with { Items = Enumerable.Range(0, 150).Select(i => valid.Items[0] with
            { Id = Guid.NewGuid(), Order = i, Description = new string('a', 32768) }).ToArray() };
        Assert.Empty(SettingsValidation.Validate(large));
        Assert.False(Store.Save(large).Success);
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public void MigrationCanRetryAfterReadFailureWithoutChangingLegacyOrIds()
    {
        Directory.CreateDirectory(directory);
        var oldPath = Path.Combine(directory, "state.json");
        File.WriteAllText(oldPath, "{\"group\":1}");
        using (var held = new FileStream(oldPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(SettingsLoadStatus.MigrationError, Store.LoadOrMigrate().Status);
        Assert.False(File.Exists(FilePath));
        var loaded = Store.LoadOrMigrate();
        Assert.True(loaded.Success);
        Assert.Equal(M2Settings.SecondGroupId, loaded.Settings!.ActiveGroupId);
        Assert.Equal(M2Settings.Create().Items.Select(i => i.Id), loaded.Settings.Items.Select(i => i.Id));
        Assert.Equal("{\"group\":1}", File.ReadAllText(oldPath));
    }
}
