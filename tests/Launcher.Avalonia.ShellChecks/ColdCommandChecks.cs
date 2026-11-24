#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST
using Launcher.AvaloniaApp;
using ShellInterop.Core.JumpLists;

// Cold --next/--previous: Fake publisher, isolated settings directory, no real Shell or Explorer.
internal static class ColdCommandChecks
{
    internal static async Task Run()
    {
        var root = Directory.CreateTempSubdirectory("jll-cold-command-");
        try
        {
            string path = Path.Combine(root.FullName, "data", "settings.json");
            string exe = Environment.ProcessPath!;
            var reports = new List<string>();
            var publisher = new FakePublisher();
            publisher.Complete();
            ShellSession Session() => new(path, () => ShellProfile.AppId, () => { }, () => publisher);
            string Pipe() => Launcher.AvaloniaApp.Program.IpcName + ".check." + Guid.NewGuid().ToString("N");
            Task<ColdCommand.Outcome> Cold(string verb, string? pipe = null) =>
                ColdCommand.RunAsync(verb, new SettingsStore(path), pipe ?? Pipe(), Session, reports.Add);
            void Write(Settings value) { var target = new SettingsStore(path); if (File.Exists(path)) target.Load(); target.Save(value); }
            Settings Saved() => new SettingsStore(path).LoadExisting();

            Group MakeGroup(string name, int order) =>
                new(name) { Order = order, Items = [new Item { Name = name + " item", Target = exe }] };
            Guid[] Sets(Settings s) => s.CategorySets.Select(set => set.Id).ToArray();

            var a = MakeGroup("A", 0); var b = MakeGroup("B", 1); var c = MakeGroup("C", 2);
            var settings = new Settings
            {
                DisplayMode = LauncherDisplayMode.MultipleCategories, Groups = [a, b, c], SelectedGroupId = a.Id,
                CategorySets =
                [
                    new() { Id = Guid.NewGuid(), Name = "S1", GroupIds = [a.Id] },
                    new() { Id = Guid.NewGuid(), Name = "S2", GroupIds = [b.Id] },
                    new() { Id = Guid.NewGuid(), Name = "S3", GroupIds = [c.Id] }
                ]
            };
            var ids = Sets(settings);
            settings.SelectedCategorySetId = ids[0];
            Write(settings);

            async Task Step(string verb, Guid expected, string name)
            {
                int before = publisher.ApplyCount;
                var outcome = await Cold(verb);
                Require(outcome == new ColdCommand.Outcome(0, false) && Saved().SelectedCategorySetId == expected &&
                    publisher.ApplyCount == before + 1 &&
                    publisher.LastDefinition!.Categories.Single()!.Name == SetGroupName(Saved()), name);
            }
            string SetGroupName(Settings s) => s.Groups.Single(g => g.Id == s.SelectedCategorySet!.GroupIds.Single()).Name;

            await Step("next", ids[1], "multiple: next A to B");
            await Step("previous", ids[0], "multiple: previous B to A");
            await Step("previous", ids[2], "multiple: previous wraps first to last");
            await Step("next", ids[0], "multiple: next wraps last to first");
            Require(reports.Count == 0, "successful runs report no error");

            // Zero and one set: normal exit, no settings write and no republish.
            foreach (int count in new[] { 0, 1 })
            {
                var edited = Saved();
                edited.CategorySets = edited.CategorySets.Take(count).ToList();
                edited.SelectedCategorySetId = edited.CategorySets.FirstOrDefault()?.Id;
                Write(edited);
                byte[] bytes = File.ReadAllBytes(path); int applied = publisher.ApplyCount;
                Require(await Cold("next") == new ColdCommand.Outcome(0, false) &&
                    await Cold("previous") == new ColdCommand.Outcome(0, false) &&
                    File.ReadAllBytes(path).SequenceEqual(bytes) && publisher.ApplyCount == applied,
                    $"{count} sets: unchanged and no republish");
            }

            // Single-category and Tasks modes keep the group cycle (order, wrap) and publish explicitly.
            foreach (var mode in new[] { LauncherDisplayMode.CustomCategory, LauncherDisplayMode.Tasks })
            {
                var edited = Saved();
                edited.DisplayMode = mode;
                edited.SelectedGroupId = a.Id;
                Write(edited);
                int applied = publisher.ApplyCount;
                Require(await Cold("next") == new ColdCommand.Outcome(0, false) && Saved().SelectedGroupId == b.Id &&
                    await Cold("previous") == new ColdCommand.Outcome(0, false) && Saved().SelectedGroupId == a.Id &&
                    await Cold("previous") == new ColdCommand.Outcome(0, false) && Saved().SelectedGroupId == c.Id &&
                    publisher.ApplyCount == applied + 3, "group cycle in " + mode);
            }
            var one = Saved();
            one.Groups = [one.Groups[0]]; one.SelectedGroupId = one.Groups[0].Id; one.CategorySets.Clear();
            one.SelectedCategorySetId = null;
            Write(one);
            int applyBeforeOne = publisher.ApplyCount;
            Require(await Cold("next") == new ColdCommand.Outcome(0, false) && publisher.ApplyCount == applyBeforeOne,
                "single group is unchanged");

            // Commands accepted while the Owner works are applied once each, in order, and the listener is then gone.
            var multi = new Settings
            {
                DisplayMode = LauncherDisplayMode.MultipleCategories, Groups = [a, b, c], SelectedGroupId = a.Id,
                CategorySets = settings.CategorySets, SelectedCategorySetId = ids[0]
            };
            File.Delete(path); // fresh revision for the rewritten fixture
            Write(multi);
            var gated = new GatedPublisher(new FakePublisher());
            ((FakePublisher)gated.Inner).Complete();
            string pipe = Pipe();
            int applyBefore = ((FakePublisher)gated.Inner).ApplyCount;
            var running = ColdCommand.RunAsync("next", new SettingsStore(path), pipe,
                () => new ShellSession(path, () => ShellProfile.AppId, () => { }, () => gated), reports.Add);
            await gated.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                Require(await AppIpc.SendAsync(pipe, "next", timeout.Token), "second command accepted during the operation");
                Require(await AppIpc.SendAsync(pipe, "activate", timeout.Token), "activate accepted during the operation");
            }
            Require(!running.IsCompleted, "Owner stays alive until the held publication completes");
            gated.Release.TrySetResult();
            var result = await running.WaitAsync(TimeSpan.FromSeconds(10));
            Require(result == new ColdCommand.Outcome(0, true) && Saved().SelectedCategorySetId == ids[2] &&
                ((FakePublisher)gated.Inner).ApplyCount == applyBefore + 2, "queued command applied once after the first");
            using (var late = new CancellationTokenSource(TimeSpan.FromMilliseconds(500)))
            {
                try { Require(!await AppIpc.SendAsync(pipe, "next", late.Token), "late command rejected"); }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or TimeoutException) { }
            }

            // Failure: selection stays saved, the Shell result is not success, and the pending journal blocks the next retry.
            var failing = new FakePublisher();
            failing.Complete(new() { Status = JumpListApplyStatus.UnknownState, ShellState = JumpListShellState.Unknown });
            reports.Clear();
            var before = Saved();
            var failed = await ColdCommand.RunAsync("next", new SettingsStore(path), Pipe(),
                () => new ShellSession(path, () => ShellProfile.AppId, () => { }, () => failing), reports.Add);
            Require(failed.ExitCode == 1 && failing.ApplyCount == 1 && Saved().SelectedCategorySetId != before.SelectedCategorySetId &&
                reports.Count == 1, "Shell failure reports, exits 1 and keeps the new selection");
            var afterFailure = Saved().SelectedCategorySetId;
            reports.Clear();
            int appliedBeforeBlocked = publisher.ApplyCount;
            var blocked = await Cold("next");
            Require(blocked.ExitCode == 1 && Saved().SelectedCategorySetId == afterFailure && reports.Count == 1 &&
                publisher.ApplyCount == appliedBeforeBlocked, "save failure stops before Shell publication");
            foreach (var journal in Directory.GetFiles(root.FullName, "shell-operation.json", SearchOption.AllDirectories))
                File.Delete(journal); // deliberate failure fixture in the isolated directory

            // Unreadable settings: nothing is written and nothing is published.
            File.WriteAllText(path, "{ not json");
            reports.Clear();
            int appliedBeforeBroken = publisher.ApplyCount;
            Require((await Cold("next")).ExitCode == 1 && File.ReadAllText(path) == "{ not json" &&
                publisher.ApplyCount == appliedBeforeBroken && reports.Count == 1, "load failure is reported and preserved");

            Console.WriteLine("PASS: cold next/previous (sets, wrap, 0/1 set, group modes, queued IPC, failures, no residual listener)");
        }
        finally { root.Delete(recursive: true); }
    }

    private static void Require(bool condition, string scenario)
    {
        if (!condition) throw new Exception(scenario);
    }

    private sealed class GatedPublisher(FakePublisher inner) : IJumpListPublisher
    {
        internal FakePublisher Inner => inner;
        internal TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously),
            Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public JumpListPublisherState State => inner.State;
        public async Task<JumpListApplyResult> ApplyPlannedAsync(JumpListDefinition candidates, JumpListPlanner planner,
            CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Release.Task;
            return await inner.ApplyPlannedAsync(candidates, planner, cancellationToken);
        }
        public Task<JumpListApplyResult> ApplyAsync(JumpListDefinition definition, CancellationToken cancellationToken = default) =>
            inner.ApplyAsync(definition, cancellationToken);
        public Task<JumpListApplyResult> DeleteListAsync(string? appUserModelId, CancellationToken cancellationToken = default) =>
            inner.DeleteListAsync(appUserModelId, cancellationToken);
        public Task<JumpListShutdownResult> ShutdownAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
            inner.ShutdownAsync(timeout, cancellationToken);
        public void Dispose() => inner.Dispose();
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
#endif
