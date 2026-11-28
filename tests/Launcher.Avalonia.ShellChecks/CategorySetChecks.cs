#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST
using Launcher.AvaloniaApp;
using System.Text.Json;
using ShellInterop.Core.JumpLists;
using System.Text.Json.Nodes;

internal static class CategorySetChecks
{
    internal static void Run()
    {
        var root = Directory.CreateTempSubdirectory("jll-category-sets-");
        try
        {
            string path = Path.Combine(root.FullName, "settings.json");
            var store = new SettingsStore(path);
            var settings = store.Load();
            var first = settings.Groups[0];
            var second = settings.Groups[1];
            first.Order = 2;
            store.Save(settings);
            var json = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            Check(json["CategorySets"] is JsonArray { Count: 0 } && json.ContainsKey("SelectedCategorySetId"),
                "ordinary save writes the empty set array and selection");
            json.Remove("CategorySets");
            json["SelectedCategorySetId"] = Guid.NewGuid();
            string undefined = json.ToJsonString();
            File.WriteAllText(path, undefined);

            settings = store.Load();
            var abandoned = new CategorySetDraft(settings);
            Check(settings.CategorySets.Count == 0 && settings.SelectedCategorySetId is null &&
                settings.SelectedCategorySet is null && abandoned.Sets.Count == 0 && abandoned.SelectedId is null &&
                settings.GetAdjacentCategorySetId(1) is null && settings.GetAdjacentCategorySetId(-1) is null &&
                File.ReadAllText(path) == undefined, "undefined sets load as empty without changing disk");
            abandoned.Sets.Add(new CategorySet { Id = Guid.NewGuid(), Name = "discarded", GroupIds = [second.Id] });
            abandoned.SelectedId = abandoned.Sets[0].Id;
            Check(settings.CategorySets.Count == 0 && settings.SelectedCategorySetId is null &&
                File.ReadAllText(path) == undefined, "cancel leaves model and disk unchanged");

            var draft = new CategorySetDraft(settings);
            var initial = new CategorySet { Id = Guid.NewGuid(), GroupIds = [first.Id, second.Id] };
            var shared = new CategorySet { Id = Guid.NewGuid(), Name = "same", GroupIds = [second.Id] };
            var empty = new CategorySet { Id = Guid.NewGuid(), Name = "empty" };
            initial.Name = shared.Name;
            draft.Sets.Add(shared);
            draft.Sets.Add(initial);
            draft.Sets.Add(empty);
            draft.SelectedId = empty.Id;
            Check(!draft.TrySave(settings, () => false) && settings.CategorySets.Count == 0 &&
                settings.SelectedCategorySetId is null && File.ReadAllText(path) == undefined,
                "failed save rolls back both fields");
            Check(draft.TrySave(settings, () => { store.Save(settings); return true; }), "explicit save");

            settings = store.Load();
            Check(settings.CategorySets is { } sets &&
                sets.Select(set => set.Id).SequenceEqual([shared.Id, initial.Id, empty.Id]) &&
                sets[1].GroupIds.SequenceEqual([first.Id, second.Id]) &&
                sets[0].GroupIds.SequenceEqual([second.Id]) && sets[0].Name == sets[1].Name &&
                sets[2].GroupIds.Count == 0 && settings.SelectedCategorySetId == empty.Id,
                "set IDs, names, both orders, shared membership, empty set and selection round trip");
            Check(settings.Groups.Select(group => group.Items.Single().Id)
                .SequenceEqual([first.Items.Single().Id, second.Items.Single().Id]), "category and item identities preserved");
            Check(settings.GetAdjacentCategorySetId(1) == shared.Id &&
                settings.GetAdjacentCategorySetId(-1) == initial.Id, "last to first and last to previous");
            settings.SelectedCategorySetId = shared.Id;
            Check(settings.GetAdjacentCategorySetId(-1) == empty.Id &&
                settings.GetAdjacentCategorySetId(1) == initial.Id, "first to last and first to next");

            draft = new CategorySetDraft(settings);
            draft.SelectedId = empty.Id;
            draft.Remove(draft.Sets[2]);
            draft.Sets[0].GroupIds.Clear();
            Check(draft.SelectedId == shared.Id && settings.CategorySets[0].GroupIds.Count == 1 &&
                settings.CategorySets.Count == 3, "selected deletion chooses first and draft does not leak");
            draft.Remove(draft.Sets[1]);
            draft.Sets[0].GroupIds.AddRange([second.Id, Guid.NewGuid(), second.Id, first.Id]);
            draft.TrySave(settings, () => { store.Save(settings); return true; });

            settings = store.Load();
            Check(settings.CategorySets.Single().GroupIds.SequenceEqual([second.Id, first.Id]) &&
                settings.GetAdjacentCategorySetId(1) == shared.Id && settings.GetAdjacentCategorySetId(-1) == shared.Id,
                "missing and duplicate references are discarded and one set stays selected");
            Check(settings.Groups.Count == 2 && settings.Groups.All(group => group.Items.Count == 1),
                "deleting a set does not delete category or item data");
            draft = new CategorySetDraft(settings);
            draft.Remove(draft.Sets.Single());
            draft.TrySave(settings, () => { store.Save(settings); return true; });
            settings = store.Load();
            Check(settings.CategorySets is { Count: 0 } && settings.SelectedCategorySetId is null &&
                settings.GetAdjacentCategorySetId(1) is null && settings.GetAdjacentCategorySetId(-1) is null,
                "empty array persists and has no selection");

            settings.CategorySets = [new() { Id = shared.Id, Name = "first" }, new() { Id = shared.Id, Name = "duplicate" }];
            File.WriteAllText(path, JsonSerializer.Serialize(settings));
            CheckInvalid("duplicate set ID");
            json["CategorySets"] = null;
            File.WriteAllText(path, json.ToJsonString());
            CheckInvalid("null set array");

            void CheckInvalid(string scenario)
            {
                string invalid = File.ReadAllText(path);
                try
                {
                    store.Load();
                    throw new Exception(scenario + " should fail validation");
                }
                catch (InvalidDataException) { }
                Check(File.ReadAllText(path) == invalid, scenario + " file is preserved");
            }

            CheckNames();
            Console.WriteLine("PASS: name suggestions, conflict comparison, and published category validation");
            Console.WriteLine("PASS: undefined and empty sets, draft isolation, rollback, persistence, order, references and cycling");
        }
        finally { root.Delete(recursive: true); }
    }

    private static void CheckNames()
    {
        const string baseName = "新しいセット";
        var draft = new CategorySetDraft(new Settings());
        Check(LauncherNames.NextAvailable(baseName, draft.Sets.Select(set => set.Name)) == baseName, "unused base name");
        foreach (var name in new[] { " 新しいセット ", "新しいセット (2)", "新しいセット (4)" })
            draft.Sets.Add(new CategorySet { Id = Guid.NewGuid(), Name = name });
        Check(LauncherNames.NextAvailable(baseName, draft.Sets.Select(set => set.Name)) == "新しいセット (3)",
            "draft names consume the base and existing suffixes but allow holes");
        Check(LauncherNames.NextAvailable("Group", [" group "]) == "Group (2)", "case and padding affect suggestions");
        Check(LauncherNames.Conflicts("Group", ["Group"]) && LauncherNames.Conflicts(" group ", ["Group"]),
            "explicit same, differently cased, or padded names conflict");
        Check(!LauncherNames.Conflicts("Group", []) && !LauncherNames.Conflicts("Group", ["Group"], "Group") &&
            !LauncherNames.Conflicts("新名称😀", ["Group"], "Group"), "self, unchanged legacy name, and free rename");

        var first = new Group("Group") { Items = [new() { Name = "Item", Target = "item.exe" }] };
        var second = new Group(" group ") { Items = [new() { Name = "Item", Target = "item.exe" }] };
        var set = new CategorySet { Id = Guid.NewGuid(), Name = first.Name, GroupIds = [first.Id, second.Id] };
        var publication = new Settings
        {
            DisplayMode = LauncherDisplayMode.MultipleCategories,
            Groups = [first, second], CategorySets = [set], SelectedCategorySetId = set.Id
        };
        JumpListDefinition Definition() => ShellUpdates.CreateDefinition(first, Environment.ProcessPath!, publication);
        Check(JumpListValidator.Validate(Definition()).Any(error => error.Code == "Category.NameDuplicate"),
            "the published NuGet validator rejects trimmed and case-insensitive duplicate group headings");
        second.Name = "Group 2";
        var definition = Definition();
        Check(!JumpListValidator.Validate(definition).Any(error => error.Code == "Category.NameDuplicate") &&
            definition.Categories.SelectMany(category => category!.Destinations).Count() == 2 &&
            set.GroupIds.SequenceEqual([first.Id, second.Id]), "rename repairs publication and preserves items and references");
    }

    private static void Check(bool passed, string scenario)
    {
        if (!passed) throw new Exception(scenario);
    }
}
#endif
