using System.Text.Json;
using Launcher.AvaloniaApp;
using ShellInterop.Core.JumpLists;

internal static class CategoryChecks
{
    internal static async Task Run(string root)
    {
        CheckDisplayModeSave(root);
        CheckGroupNames(root);
        var normal = new Fixture(root, "category");
        var initial = normal.Store.LoadExisting();
        Require(initial.Groups[0].Name == "Renamed" && initial.Groups[0].CategoryDisplayName == "Category",
            "independent category title");

        var shell = normal.Open((definition, attempt) =>
        {
            Require(definition.Category?.Name == "Category" && definition.Tasks.Count == 3, "category and navigation");
            Require(JumpListValidator.Validate(definition).Count == 0, "invalid category definition");
            var tracking = definition.RemovedDestinationTracking!;
            Require(tracking.MatchOnly.Any(m => m.Key == Key(normal.Hidden) && m.Arguments == Args(normal.Hidden) &&
                m.ApplicationPath == Environment.ProcessPath && m.PathPolicy == JumpDestinationPathPolicy.RequirePathMatch),
                "hidden group exact match");
            Require(tracking.MatchOnly.Any(m => m.Key == Key(normal.Excluded)) &&
                tracking.ExcludedDestinationKeys.Contains(Key(normal.Excluded)), "already excluded tracking");
            var destinations = definition.Category!.Destinations;
            var fallback = definition.Category.TasksFallback!;
            Require(destinations.Select(d => d.Key).SequenceEqual(fallback.Select(e => e!.Key)) &&
                destinations.All(d => d.Link.Arguments == "--run-item " + d.Key && d.PathPolicy == JumpDestinationPathPolicy.RequirePathMatch),
                "fallback identities");
            if (attempt == 1)
            {
                Require(destinations.Single().Key == Key(normal.Active), "selected group only");
                return Pending(normal.Active, normal.Hidden);
            }
            Require(normal.Saved(normal.Active) == JumpListItemVisibility.Excluded &&
                normal.Saved(normal.Hidden) == JumpListItemVisibility.Excluded, "retry before durable save");
            Require(tracking.MatchOnly.Count == 3 && tracking.ExcludedDestinationKeys.Count == 3 &&
                destinations.Count == 0 && fallback.Count == 0, "retry resurrected a removal");
            return Applied(JumpListDisplayMode.CategoryEmpty);
        });
        var sync = new AutoShellSync(shell.UpdateAsync, () => { });
        sync.SelectionChanged(normal.Group);
        Require(normal.Attempts == 0, "auto-sync off applied");
        Require(await sync.ManualUpdateAsync(normal.Group) && sync.State == AutoShellSync.SyncState.Off &&
            normal.Attempts == 2 && !File.Exists(normal.Journal), "Pending did not resolve and commit");
        Require(RunItemService.Resolve(normal.Store.LoadExisting(), normal.Active.Id).Target == normal.Active.Target,
            "exclusion changed RunItem");

        normal.Settings.DisplayMode = LauncherDisplayMode.Tasks;
        normal.Store.Save(normal.Settings);
        Require(normal.Store.LoadExisting().RemovedDestinationTrackingEnabled, "Tasks lost tracking opt-in");
        shell = normal.Open((definition, _) =>
        {
            Require(definition.Category is null && definition.Tasks.Count == 3 &&
                definition.RemovedDestinationTracking?.MatchOnly.Count == 3, "tracked Tasks resurrected an item");
            return Applied(JumpListDisplayMode.TasksOnly);
        });
        Require(await shell.UpdateAsync(normal.Group), "tracked Tasks failed");

        var fallbackFixture = new Fixture(root, "fallback");
        shell = fallbackFixture.Open((definition, attempt) =>
        {
            Require(definition.Category?.Destinations.Single().Key == Key(fallbackFixture.Active) &&
                definition.Category.TasksFallback?.Single()?.Key == Key(fallbackFixture.Active) &&
                definition.Tasks.Count == 3, "fallback duplicated Tasks or included excluded item");
            return attempt == 1
                ? Applied(JumpListDisplayMode.TasksFallback, JumpListFallbackReason.PrivacyAccessDenied)
                : Applied(JumpListDisplayMode.CategoryAndTasks);
        });
        Require(await shell.UpdateAsync(fallbackFixture.Group) && shell.EffectiveDisplayMode == JumpListDisplayMode.TasksFallback &&
            shell.FallbackReason == JumpListFallbackReason.PrivacyAccessDenied && shell.LastApplyResult?.VisuallyConfirmed == false, "fallback result");
        Require(await shell.UpdateAsync(fallbackFixture.Group) && shell.EffectiveDisplayMode == JumpListDisplayMode.CategoryAndTasks &&
            shell.FallbackReason == JumpListFallbackReason.None, "category not retried");

        fallbackFixture.Group.Items.Insert(0, new Item { Kind = "Separator" });
        fallbackFixture.Store.Save(fallbackFixture.Settings);
        shell = fallbackFixture.Open((definition, _) =>
        {
            Require(definition.Category is null && definition.Entries[3]!.IsSeparator &&
                definition.Tasks[3]?.Arguments == Args(fallbackFixture.Active) &&
                definition.RemovedDestinationTracking?.MatchOnly.Count == 3, "separator deferral lost entries or tracking");
            return Applied(JumpListDisplayMode.TasksOnly);
        });
        Require(await shell.UpdateAsync(fallbackFixture.Group) && shell.CategoryDeferredForSeparators, "separator reason missing");

        var saveFailure = new Fixture(root, "save-failure");
        shell = saveFailure.Open((_, _) => Pending(saveFailure.Active));
        using (File.Open(saveFailure.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Require(!await shell.UpdateAsync(saveFailure.Group), "save failure reported success");
        Require(saveFailure.Attempts == 1 && saveFailure.Saved(saveFailure.Active) == JumpListItemVisibility.Visible &&
            saveFailure.Active.JumpListVisibility == JumpListItemVisibility.Visible && !File.Exists(saveFailure.Journal),
            "save failure retried, changed state, or marked Shell unknown");
        using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(saveFailure.Directory, "last-result.json"))))
            Require(!doc.RootElement.GetProperty("Succeeded").GetBoolean() &&
                doc.RootElement.GetProperty("ShellState").GetInt32() == (int)JumpListShellState.Unchanged,
                "Pending was recorded as committed or unknown");

        foreach (bool unknown in new[] { false, true })
        {
            var capped = new Fixture(root, unknown ? "retry-unknown" : "retry-pending");
            shell = capped.Open((_, attempt) => attempt == 1 ? Pending(capped.Active) : unknown ? CommitFailed() : Pending(capped.Hidden));
            Require(!await shell.UpdateAsync(capped.Group) && capped.Attempts == 2 && File.Exists(capped.Journal) == unknown &&
                capped.Saved(capped.Active) == JumpListItemVisibility.Excluded &&
                capped.Saved(capped.Hidden) == JumpListItemVisibility.Visible, "retry limit or journal");
        }

        var timeout = new Fixture(root, "pending-shutdown");
        shell = timeout.Open((_, _) => Pending(timeout.Active), timeoutShutdown: true);
        Require(!await shell.UpdateAsync(timeout.Group) && timeout.Attempts == 1 && File.Exists(timeout.Journal) &&
            timeout.Saved(timeout.Active) == JumpListItemVisibility.Visible, "Pending continued after shutdown failure");

        await Restore(root, "restore", Applied(JumpListDisplayMode.CategoryAndTasks), 2, JumpListItemVisibility.Visible);
        await Restore(root, "restore-commit-failed", CommitFailed(), 2, JumpListItemVisibility.RestorePending);
        await Restore(root, "restore-first-failed", CommitFailed(), 1, JumpListItemVisibility.Excluded);
        await Restore(root, "restore-save-failed", Applied(JumpListDisplayMode.CategoryAndTasks), 1, JumpListItemVisibility.Excluded);
        await Restore(root, "restore-final-save-failed", Applied(JumpListDisplayMode.CategoryAndTasks), 2, JumpListItemVisibility.RestorePending);

        await MultipleCategories(root);
    }

    private static void CheckDisplayModeSave(string root)
    {
        var settings = new Settings();
        var store = new SettingsStore(Path.Combine(root, "display-mode", "settings.json"));
        store.Save(settings);

        Require(!settings.TryChangeDisplayMode(LauncherDisplayMode.MultipleCategories, () => false),
            "failed display mode save was reported as successful");
        Require(settings.DisplayMode == LauncherDisplayMode.Tasks && !settings.RemovedDestinationTrackingEnabled &&
            store.LoadExisting().DisplayMode == LauncherDisplayMode.Tasks, "failed save changed mode or tracking");
        Require(settings.TryChangeDisplayMode(LauncherDisplayMode.CustomCategory, () =>
        {
            store.Save(settings);
            return true;
        }), "display mode save failed");
        var saved = store.LoadExisting();
        Require(saved.DisplayMode == LauncherDisplayMode.CustomCategory && saved.RemovedDestinationTrackingEnabled,
            "saved mode and tracking did not survive reload");
    }

    private static void CheckGroupNames(string root)
    {
        var group = new Group("新しいグループ") { Items = [new() { Name = "Item", Target = "item.exe" }] };
        Require(group.Name == "新しいグループ" && group.CategoryDisplayName == group.Name, "new group name defaults");
        group.CategoryDisplayName = "Independent category";
        var settings = new Settings { DisplayMode = LauncherDisplayMode.MultipleCategories, Groups = [group],
            CategorySets = [new() { Id = Guid.NewGuid(), Name = "Set", GroupIds = [group.Id] }] };
        var store = new SettingsStore(Path.Combine(root, "group-names.json"));

        store.Save(settings);
        var saved = store.LoadExisting();
        var definition = ShellUpdates.CreateDefinition(saved.Groups.Single(), Environment.ProcessPath!, saved);
        Require(definition.Categories.Single()!.Name == "新しいグループ", "multiple used the single category name");

        settings.Groups.Remove(group);
        store.Save(settings);
        saved = store.LoadExisting();
        Require(saved.Groups.Count == 0 &&
            ShellUpdates.CreateDefinition(null, Environment.ProcessPath!, saved).Categories.Count == 0,
            "deleted group was saved or generated");

        var replacement = new Group("Replacement") { Items = [new() { Name = "Item", Target = "item.exe" }] };
        settings.Groups.Add(replacement);
        settings.CategorySets[0].GroupIds = [replacement.Id];
        store.Save(settings);
        saved = store.LoadExisting();
        Require(saved.Groups.Single().Id == replacement.Id &&
            ShellUpdates.CreateDefinition(saved.Groups.Single(), Environment.ProcessPath!, saved).Categories.Single()!.Name == "Replacement",
            "replacement inherited a deleted group category");
    }

    private static async Task MultipleCategories(string root)
    {
        var fixture = new Fixture(root, "multiple");
        var other = fixture.Settings.Groups[1];
        var earlier = new Item { Name = "Earlier", Target = "earlier.exe", Order = -2 };
        var separator = new Item { Kind = "Separator", Order = -1 };
        fixture.Group.Items.AddRange([earlier, separator]);
        other.Items.Add(new Item { Kind = "Separator", Order = -1 });
        fixture.Group.Order = 3;
        fixture.Settings.Groups.Add(new Group("Empty") { Order = 1 });
        fixture.Settings.Groups.Add(new Group("Separators only") { Order = 1, Items = [new Item { Kind = "Separator" }] });
        var hidden = new Item { Name = "Hidden", Target = "hidden.exe", JumpListVisibility = JumpListItemVisibility.Excluded };
        fixture.Settings.Groups.Add(new Group("Fully excluded") { Order = 2, Items = [hidden] });
        fixture.Settings.DisplayMode = LauncherDisplayMode.MultipleCategories;
        var selectedSet = new CategorySet { Id = Guid.NewGuid(), Name = "First", GroupIds = fixture.Settings.Groups
            .OrderBy(group => group.Id == fixture.Group.Id).Select(group => group.Id).ToList() };
        fixture.Settings.CategorySets = [selectedSet];
        fixture.Settings.SelectedCategorySetId = selectedSet.Id;
        fixture.Store.Save(fixture.Settings);
        var saved = fixture.Store.LoadExisting();
        Require(saved.DisplayMode == LauncherDisplayMode.MultipleCategories &&
            saved.RemovedDestinationTrackingEnabled && saved.SelectedGroupId == fixture.Group.Id, "multiple settings round trip");

        var definition = ShellUpdates.CreateDefinition(fixture.Group, Environment.ProcessPath!, saved);
        Require(definition.Category is null && definition.Categories.Select(c => c?.Name).SequenceEqual(new[] { "Other", "Renamed" }) &&
            definition.Categories[0]!.Destinations.Single().Key == Key(fixture.Hidden) &&
            definition.Categories[1]!.Destinations.Select(d => d.Key).SequenceEqual(new[] { Key(earlier), Key(fixture.Active) }),
            "category order, item order, or empty headings");
        Require(definition.Entries.All(e => e?.IsSeparator == false) &&
            definition.Tasks.Select(t => t?.Arguments).SequenceEqual(new[] { "--previous", "--next", "--activate" }) &&
            definition.Categories[0]!.TasksFallback is null &&
            definition.Categories[1]!.TasksFallback is null &&
            JumpListValidator.Validate(definition).Count == 0, "navigation and selected group keyed fallback");
        var first = ShellUpdates.ProjectSet(definition, new() { BeginListSlots = 8, Phase = JumpListPlanPhase.Initial });
        Require(!first.AutoSeparateTasksFallback && JumpListValidator.Validate(first).Count == 0 &&
            first.Categories.SelectMany(category => category!.TasksFallback!).Count(entry => entry!.Task?.Arguments == "--no-op") == 2 &&
            first.Categories[1]!.TasksFallback!.Select(entry => entry!.Task!.Title).SequenceEqual(
                new[] { "Renamed", "  ├─ " + earlier.Name, "  └─ " + fixture.Active.Name }), "initial fallback shape");
        var twoHeadingRetry = ShellUpdates.ProjectSet(definition, new()
        {
            BeginListSlots = 7, Phase = JumpListPlanPhase.PrivacyFallbackRetry
        });
        Require(!twoHeadingRetry.AutoSeparateTasksFallback && JumpListValidator.Validate(twoHeadingRetry).Count == 0 &&
            twoHeadingRetry.Categories.All(category => category!.TasksFallback!.Count == category.Destinations.Count + 1 &&
                category.TasksFallback[0]!.Task!.Arguments == "--no-op"), "retry with two identical headings");
        var retry = ShellUpdates.ProjectSet(definition, new()
        {
            BeginListSlots = 5, Phase = JumpListPlanPhase.PrivacyFallbackRetry,
            ExcludedDestinationKeys = [Key(fixture.Hidden)]
        });
        Require(!retry.AutoSeparateTasksFallback && JumpListValidator.Validate(retry).Count == 0 &&
            retry.Categories.Single()!.TasksFallback!.Select(entry => entry!.Key).SequenceEqual(new[] { null, Key(earlier), Key(fixture.Active) }),
            "retry lost eligible items or ignored exclusions");
        foreach (uint slots in new uint[] { 0, 1, 2, 3, 4 })
        {
            var tiny = ShellUpdates.ProjectSet(definition, new() { BeginListSlots = slots, Phase = JumpListPlanPhase.Initial });
            Require(tiny.Tasks.Count == 3 && tiny.Categories.Sum(category => category!.Destinations.Count) == 3 &&
                tiny.Categories.All(category => category!.TasksFallback!.Count == category.Destinations.Count + 1), "tiny slot count affected registration");
        }
        var tracking = definition.RemovedDestinationTracking!;
        var excludedKeys = new[] { Key(fixture.Excluded), Key(hidden) };
        Require(tracking.MatchOnly.Select(m => m.Key).ToHashSet().SetEquals(excludedKeys) &&
            tracking.ExcludedDestinationKeys.ToHashSet().SetEquals(excludedKeys),
            "separators entered tracking or an excluded item was lost");

        var shell = fixture.Open((plan, attempt) =>
        {
            if (attempt == 1) return Pending(fixture.Hidden);
            Require(fixture.Saved(fixture.Hidden) == JumpListItemVisibility.Excluded &&
                plan.Categories.Count == 1 && plan.Categories[0]!.Name == "Renamed" &&
                plan.RemovedDestinationTracking!.ExcludedDestinationKeys.Contains(Key(fixture.Hidden)),
                "retry did not durably exclude the non-selected group's removal");
            return Applied(JumpListDisplayMode.CategoryAndTasks);
        });
        Require(await shell.UpdateAsync(fixture.Group) && fixture.Attempts == 2 &&
            shell.EffectiveDisplayMode == JumpListDisplayMode.CategoryAndTasks &&
            shell.FallbackReason == JumpListFallbackReason.None && !shell.CategoryDeferredForSeparators &&
            !File.Exists(fixture.Journal), "multiple Pending did not resolve to categories");
        Require(Separators(fixture.Settings).SequenceEqual(Separators(saved)) &&
            Separators(fixture.Store.LoadExisting()).SequenceEqual(Separators(saved)),
            "multiple update changed a separator in memory or on disk");

        var off = new AutoShellSync(shell.UpdateAsync, () => { }, shell.SyncKey);
        fixture.Settings.DisplayMode = LauncherDisplayMode.Tasks;
        fixture.Store.Save(fixture.Settings);
        off.SelectionChanged(other);
        var tasks = ShellUpdates.CreateDefinition(other, Environment.ProcessPath!, fixture.Settings);
        Require(tasks.Entries.Count == 4 && tasks.Entries[3]!.IsSeparator &&
            tasks.RemovedDestinationTracking!.ExcludedDestinationKeys.Contains(Key(fixture.Hidden)),
            "mode switch lost the separator or resurrected an excluded item");
        fixture.Settings.DisplayMode = LauncherDisplayMode.MultipleCategories;
        fixture.Store.Save(fixture.Settings);
        off.SelectionChanged(fixture.Group);
        Require(off.State == AutoShellSync.SyncState.Off && fixture.Attempts == 2,
            "changing the display mode while auto-sync was off triggered Apply");

        shell = fixture.Open((plan, attempt) =>
        {
            bool restored = plan.Categories.Single()!.Destinations.Any(d => d.Key == Key(fixture.Excluded));
            Require(restored == (attempt == 2) &&
                fixture.Saved(fixture.Excluded) == (attempt == 1 ? JumpListItemVisibility.Excluded : JumpListItemVisibility.RestorePending),
                "multiple restore registered before durable release");
            return Applied(JumpListDisplayMode.TasksFallback, JumpListFallbackReason.PrivacyAccessDenied);
        });
        var sync = new AutoShellSync(shell.UpdateAsync, () => { }, shell.SyncKey,
            () => shell.FallbackReason == JumpListFallbackReason.PrivacyAccessDenied);
        Require(await sync.ManualUpdateAsync(fixture.Group, async () =>
        {
            Require(!await sync.ManualUpdateAsync(fixture.Group), "restore allowed another operation");
            return await shell.RestoreItemAsync(fixture.Group, fixture.Excluded.Id);
        }) && fixture.Attempts == 2 && sync.State == AutoShellSync.SyncState.Off &&
            fixture.Saved(fixture.Excluded) == JumpListItemVisibility.Visible, "keyed fallback restore failed");

        shell = fixture.Open((plan, attempt) =>
        {
            Require(plan.Categories.Single()!.Name == (attempt == 1 ? "Renamed" : "New heading"), "category name update missing");
            return Applied(JumpListDisplayMode.CategoryAndTasks);
        });
        sync = new AutoShellSync(shell.UpdateAsync, () => { }, shell.SyncKey,
            () => shell.FallbackReason == JumpListFallbackReason.PrivacyAccessDenied);
        sync.Start(true, fixture.Group);
        sync.SelectionChanged(other);
        Require(fixture.Attempts == 1, "multiple reapplied on selection alone");
        separator.Order = 1;
        fixture.Store.Save(fixture.Settings);
        sync.SelectionChanged(fixture.Group);
        Require(fixture.Attempts == 1, "multiple reapplied when only a separator moved");
        fixture.Group.CategoryDisplayName = "Unused single category heading";
        sync.SelectionChanged(fixture.Group);
        Require(fixture.Attempts == 1, "multiple reapplied for a single category name");
        fixture.Group.Name = "New heading";
        fixture.Settings.SelectedGroupId = other.Id;
        fixture.Store.Save(fixture.Settings);
        sync.SelectionChanged(other);
        Require(fixture.Attempts == 2, "non-selected group rename did not sync");
        await sync.StopAndWaitAsync();

        var duplicate = new Group("new heading") { Items = [new() { Name = "Item", Target = "item.exe" }] };
        fixture.Settings.Groups.Add(duplicate);
        selectedSet.GroupIds.Add(duplicate.Id);
        fixture.Store.Save(fixture.Settings);
        shell = fixture.Open((_, _) => throw new Exception("duplicate group heading reached publisher"));
        Require(!await shell.UpdateAsync(fixture.Group) && fixture.Attempts == 0 &&
            fixture.Status.Contains("グループ名が重複"), "duplicate group heading was not explained");
        fixture.Settings.Groups.Remove(duplicate);
        selectedSet.GroupIds.Remove(duplicate.Id);
        fixture.Store.Save(fixture.Settings);

        var switching = new Fixture(root, "multiple-switch");
        switching.Settings.DisplayMode = LauncherDisplayMode.MultipleCategories;
        var firstSet = new CategorySet { Id = Guid.NewGuid(), Name = "First", GroupIds = [switching.Group.Id] };
        var emptySelection = new CategorySet { Id = Guid.NewGuid(), Name = "Empty" };
        switching.Settings.CategorySets = [firstSet, emptySelection];
        switching.Settings.SelectedCategorySetId = firstSet.Id;
        switching.Store.Save(switching.Settings);
        shell = switching.Open((plan, attempt) =>
        {
            Require(attempt == 1 ? plan.Categories.Single()!.Name == switching.Group.Name : plan.Categories.Count == 0,
                "publication ignored the selected set");
            return attempt == 1 ? Applied(JumpListDisplayMode.TasksFallback, JumpListFallbackReason.PrivacyAccessDenied)
                : CommitFailed();
        });
        sync = new AutoShellSync(shell.UpdateAsync, () => { }, shell.SyncKey);
        Require(await sync.ManualUpdateAsync(switching.Group, explicitSelection: true) &&
            sync.State == AutoShellSync.SyncState.Off && shell.AppliedCategorySetId == firstSet.Id,
            "explicit selection did not publish while auto-sync was off");
        switching.Settings.SelectedCategorySetId = switching.Settings.GetAdjacentCategorySetId(1);
        switching.Store.Save(switching.Settings);
        Require(!await sync.ManualUpdateAsync(switching.Group, explicitSelection: true) &&
            shell.RequestedCategorySetId == emptySelection.Id && shell.AppliedCategorySetId == firstSet.Id &&
            switching.Settings.SelectedCategorySetId == emptySelection.Id, "failed publication changed the applied or selected set");

        var onlySeparators = new Fixture(root, "multiple-empty");
        onlySeparators.Settings.DisplayMode = LauncherDisplayMode.MultipleCategories;
        var noSet = ShellUpdates.CreateDefinition(onlySeparators.Group, Environment.ProcessPath!, onlySeparators.Settings);
        Require(noSet.Categories.Count == 0 && noSet.Tasks.Count == 3, "no set must publish only the fixed Tasks");
        var emptySet = new CategorySet { Id = Guid.NewGuid(), Name = "Empty",
            GroupIds = onlySeparators.Settings.Groups.Select(group => group.Id).ToList() };
        onlySeparators.Settings.CategorySets = [emptySet];
        onlySeparators.Settings.SelectedCategorySetId = emptySet.Id;
        foreach (var group in onlySeparators.Settings.Groups)
            group.Items = [new Item { Kind = "Separator" }];
        onlySeparators.Store.Save(onlySeparators.Settings);
        shell = onlySeparators.Open((plan, _) =>
        {
            Require(plan.Categories.Count == 0 && plan.Entries.Count == 3 &&
                plan.Entries.All(e => e?.IsSeparator == false) && plan.RemovedDestinationTracking!.MatchOnly.Count == 0,
                "separator-only groups produced categories, tasks, or tracking");
            return Applied(JumpListDisplayMode.TasksOnly);
        });
        Require(await shell.UpdateAsync(onlySeparators.Group) && shell.MultipleCategoriesEmpty &&
            shell.EffectiveDisplayMode == JumpListDisplayMode.TasksOnly &&
            shell.FallbackReason == JumpListFallbackReason.None && !shell.CategoryDeferredForSeparators,
            "empty multiple mode did not keep only the fixed Tasks");

        other.Items.AddRange(Enumerable.Range(0, 94).Select(i => new Item { Name = "Item " + i, Target = "item.exe" }));
        fixture.Store.Save(fixture.Settings);
        definition = ShellUpdates.CreateDefinition(fixture.Group, Environment.ProcessPath!, fixture.Settings);
        Require(definition.Categories.Sum(c => c!.Destinations.Count) == 97 && definition.Tasks.Count == 3 &&
            JumpListValidator.Validate(definition).Count == 0, "multiple category candidate count");
        other.Items.Add(new Item { Name = "Overflow", Target = "item.exe" });
        fixture.Store.Save(fixture.Settings);
        definition = ShellUpdates.CreateDefinition(fixture.Group, Environment.ProcessPath!, fixture.Settings);
        var projected = ShellUpdates.ProjectSet(definition, new() { BeginListSlots = 2, Phase = JumpListPlanPhase.Initial });
        Require(definition.Categories.Sum(category => category!.Destinations.Count) == 98 &&
            projected.Categories.Sum(category => category!.Destinations.Count) == 98,
            "slot count affected registration");
        shell = fixture.Open((_, _) => throw new Exception("duplicate ID reached publisher"));

        other.Items[^1].Id = fixture.Active.Id;
        fixture.Store.Save(fixture.Settings);
        Require(!await shell.UpdateAsync(fixture.Group) && fixture.Attempts == 0 &&
            fixture.Status.Contains("重複"), "duplicate destination key reached publisher");

        static IEnumerable<(Guid GroupId, Guid ItemId, int Order)> Separators(Settings settings) =>
            settings.Groups.SelectMany(g => g.Items.Where(i => i.Kind == "Separator").Select(i => (g.Id, i.Id, i.Order)));
    }

    private static async Task Restore(string root, string name, JumpListApplyResult failureOrSuccess, int expectedAttempts,
        JumpListItemVisibility expected)
    {
        var fixture = new Fixture(root, name);
        FileStream? locked = null;
        var shell = fixture.Open((definition, attempt) =>
        {
            var tracking = definition.RemovedDestinationTracking!;
            bool shown = definition.Category!.Destinations.Any(d => d.Key == Key(fixture.Excluded));
            if (attempt == 1)
            {
                Require(!shown && tracking.ExcludedDestinationKeys.Contains(Key(fixture.Excluded)) &&
                    fixture.Saved(fixture.Excluded) == JumpListItemVisibility.Excluded, "restore did not start excluded");
                if (name == "restore-first-failed") return failureOrSuccess;
                if (name == "restore-save-failed")
                    locked = File.Open(fixture.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                return Applied(JumpListDisplayMode.CategoryAndTasks);
            }
            Require(shown && !tracking.ExcludedDestinationKeys.Contains(Key(fixture.Excluded)) &&
                fixture.Saved(fixture.Excluded) == JumpListItemVisibility.RestorePending, "restore applied before release was saved");
            if (name == "restore-final-save-failed")
                locked = File.Open(fixture.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return failureOrSuccess;
        });
        try
        {
            Require(await shell.RestoreItemAsync(fixture.Group, fixture.Excluded.Id) == (expected == JumpListItemVisibility.Visible),
                "restore result");
        }
        finally { locked?.Dispose(); }
        var saved = fixture.Store.LoadExisting();
        var ordinary = ShellUpdates.CreateDefinition(saved.Groups[0], Environment.ProcessPath!, saved);
        Require(fixture.Attempts == expectedAttempts && fixture.Saved(fixture.Excluded) == expected &&
            fixture.Excluded.JumpListVisibility == expected && File.Exists(fixture.Journal) == !failureOrSuccess.Succeeded &&
            ordinary.RemovedDestinationTracking!.ExcludedDestinationKeys.Contains(Key(fixture.Excluded)) ==
                (expected != JumpListItemVisibility.Visible), "restore did not preserve durable intent on failure");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static string Key(Item item) => item.Id.ToString("N");
    private static string Args(Item item) => "--run-item " + Key(item);
    private static JumpListApplyResult Applied(JumpListDisplayMode mode, JumpListFallbackReason reason = JumpListFallbackReason.None) =>
        new() { Status = JumpListApplyStatus.Success, ShellState = JumpListShellState.Applied, EffectiveDisplayMode = mode, FallbackReason = reason };
    private static JumpListApplyResult CommitFailed() =>
        new() { Status = JumpListApplyStatus.CommitFailed, ShellState = JumpListShellState.Unknown };
    private static JumpListApplyResult Pending(params Item[] items) => new()
    {
        Status = JumpListApplyStatus.RemovedDestinationsPending,
        ShellState = JumpListShellState.Unchanged,
        RemovedDestinations = items.Select(i => new RemovedDestination(Key(i), RemovedDestinationKind.Matched, MatchConfidence.Exact,
            false, Environment.ProcessPath, Args(i))).ToArray()
    };

    private sealed class Fixture
    {
        internal readonly Item Active = new() { Name = "Active", Target = "active.exe" };
        internal readonly Item Hidden = new() { Name = "Hidden", Target = "hidden.exe" };
        internal readonly Item Excluded = new() { Name = "Excluded", Target = "excluded.exe", JumpListVisibility = JumpListItemVisibility.Excluded };
        internal readonly Group Group;
        internal readonly Settings Settings;
        internal readonly string Directory;
        internal string SettingsPath => Path.Combine(Directory, "settings.json");
        internal string Journal => Path.Combine(Directory, "shell-operation.json");
        internal readonly SettingsStore Store;
        internal int Attempts { get; private set; }
        internal string Status { get; private set; } = "";

        internal Fixture(string root, string name)
        {
            Directory = Path.Combine(root, name);
            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllText(Path.Combine(Directory, "owner.txt"), ShellProfile.AppId + "|" + Environment.ProcessPath);
            Group = new("Category") { Items = [Active, Excluded] };
            Group.Name = "Renamed";
            Settings = new() { DisplayMode = LauncherDisplayMode.CustomCategory, SelectedGroupId = Group.Id,
                Groups = [Group, new("Other") { Items = [Hidden] }] };
            Store = new(SettingsPath);
            Store.Save(Settings);
        }

        internal JumpListItemVisibility Saved(Item item) =>
            Store.LoadExisting().Groups.SelectMany(g => g.Items).Single(i => i.Id == item.Id).JumpListVisibility;

        internal ShellUpdates Open(Func<JumpListDefinition, int, JumpListApplyResult> apply, bool timeoutShutdown = false)
        {
            Attempts = 0;
            var shell = new ShellUpdates(Settings, Store, text => Status = text, () => new ShellSession(Directory,
                () => Require(VmGate.Armed && !File.Exists(Journal), "operation gate"),
                () => new FakePublisher
                {
                    ApplyResult = definition =>
                    {
                        Require(File.Exists(Journal), "Apply without journal");
                        return apply(definition, ++Attempts);
                    },
                    TimeoutShutdown = timeoutShutdown
                },
                () => { }));
            return shell;
        }
    }
}
