
#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST
using Launcher.AvaloniaApp;

internal static class JumpListSlotChecks
{
    internal static void Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "jll-slot-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            ReadAndValidate(Path.Combine(root, "read"));
            ChangeAndUndo(Path.Combine(root, "change"));
            CheckCompetition(Path.Combine(root, "competition"));
            CheckFailures(Path.Combine(root, "failures"));
            Console.WriteLine("PASS: JumpList slot registry (isolated fake; no real registry or shell)");
        }
        finally
        {
            string resolved = Path.GetFullPath(root);
            if (string.Equals(Path.GetDirectoryName(resolved), Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())),
                    StringComparison.OrdinalIgnoreCase) && Path.GetFileName(resolved).StartsWith("jll-slot-check-", StringComparison.Ordinal))
                Directory.Delete(resolved, recursive: true);
        }
    }

    private static void ReadAndValidate(string root)
    {
        var f = new Fixture(root);
        var controller = f.Controller;
        var registry = f.Registry;
        Require(controller.Read().Values.Preferred == SlotValue.Missing, "both missing: no assumed default");
        registry.SystemValue = SlotValue.Dword(20);
        Require(controller.Read().Values.Preferred == registry.SystemValue, "system only");
        registry.User = SlotValue.Dword(5);
        Require(controller.Read().Values.Preferred == registry.User, "user priority with both set");
        registry.SystemValue = SlotValue.Missing;
        Require(controller.Read().Values.Preferred == registry.User, "user only");
        registry.User = SlotValue.Dword(uint.MaxValue);
        Require(controller.Read().Values.User.Number == uint.MaxValue && !JumpListSlotSettings.IsInRange(uint.MaxValue),
            "unsigned range");
        Require(controller.Prepare(SlotAction.Set, 0) is null && controller.Prepare(SlotAction.Set, 101) is null &&
            controller.Prepare(SlotAction.Set, 1) is not null && controller.Prepare(SlotAction.Set, 100) is not null, "input bounds");
        registry.User = new(SlotValueState.Unsupported, Type: 1, Detail: "test");
        Require(controller.Read().Values.User.State == SlotValueState.Unsupported &&
            controller.Prepare(SlotAction.Set, 1) is null && controller.Prepare(SlotAction.Clear) is null,
            "unsupported user value is preserved");
        registry.User = SlotValue.Failed("denied");
        Require(controller.Read().Values.Preferred.State == SlotValueState.ReadFailed &&
            controller.Prepare(SlotAction.Set, 1) is null, "failed user read does not fall back");
        registry.User = SlotValue.Missing;
        registry.SystemValue = SlotValue.Failed("denied");
        Require(controller.Prepare(SlotAction.Set, 1) is null && registry.Writes == 0 && !Directory.Exists(root),
            "failed system read, read-only path has no journal");
    }

    private static void ChangeAndUndo(string root)
    {
        var f = new Fixture(root);
        var controller = f.Controller;
        var registry = f.Registry;
        registry.SystemValue = SlotValue.Dword(20);

        var change = Plan(controller, SlotAction.Set, 30);
        Expect(controller.Execute(change, approved: false), JumpListSlotSettings.Outcome.Cancelled);
        Require(registry.Writes == 0 && !Directory.Exists(root), "cancel creates no lock or journal");
        registry.BeforeWrite = () =>
        {
            var saved = f.Store.Load();
            Require(saved?.LastOperation is { Status: SlotOperationStatus.Pending } operation &&
                operation.Before.User == SlotValue.Missing && operation.Planned == SlotValue.Dword(30),
                "pending backup exists before write");
        };
        Expect(controller.Execute(change, approved: true), JumpListSlotSettings.Outcome.Confirmed);
        registry.BeforeWrite = null;

        var settingsPath = Path.Combine(root, "configuration.json");
        var normal = new DirectJumpListStore(settingsPath);
        var savedConfig = normal.Save(DirectJumpListSettings.Initial(), null).Snapshot!;
        var shellPath = Path.Combine(root, "publication.json");
        int publications = 0;
        var shell = new DirectShellService(normal, shellPath, "Fixture", Environment.ProcessPath!, "fixture",
            (_, _, _) => { publications++; return new(DirectShellOutcome.Normal); }, action => action(), simulated: true);
        var shellBefore = shell.ReadStatus();

        var restarted = f.NewController();
        Require(restarted.Read().CanUndo && restarted.Read().Journal?.Undo?.Readback == SlotValue.Dword(30),
            "durable confirmed record");
        Expect(restarted.Execute(Plan(restarted, SlotAction.Undo), true), JumpListSlotSettings.Outcome.Confirmed);
        Require(registry.User == SlotValue.Missing && !restarted.Read().CanUndo, "undo original missing value");
        Require(restarted.Read().Values.Preferred == registry.SystemValue, "system remains after undo");

        registry.User = SlotValue.Dword(uint.MaxValue);
        Expect(restarted.Execute(Plan(restarted, SlotAction.Clear), true), JumpListSlotSettings.Outcome.Confirmed);
        Require(registry.User == SlotValue.Missing && restarted.Read().Values.Preferred == registry.SystemValue, "clear user only");
        Expect(restarted.Execute(Plan(restarted, SlotAction.Undo), true), JumpListSlotSettings.Outcome.Confirmed);
        Require(registry.User == SlotValue.Dword(uint.MaxValue), "exact restoration outside input bounds");
        Require(publications == 0 && shell.ReadStatus() == shellBefore && !File.Exists(shellPath) &&
            normal.Load().Snapshot?.Revision == savedConfig.Revision, "no publication or configuration revision");
    }

    private static void CheckCompetition(string root)
    {
        var f = new Fixture(root);
        var general = f.Controller;
        var dev = f.NewController();
        var registry = f.Registry;
        var initial = Plan(general, SlotAction.Set, 8);
        general.MeasurementActive = () => true;
        Expect(general.Execute(initial, true), JumpListSlotSettings.Outcome.Busy);
        Require(registry.Writes == 0, "measurement blocks approved registry write");
        general.MeasurementActive = null;
        registry.SystemValue = SlotValue.Dword(20);
        Expect(general.Execute(initial, true), JumpListSlotSettings.Outcome.Changed);
        Require(registry.Writes == 0, "HKLM change after approval");

        var generalPlan = Plan(general, SlotAction.Set, 8);
        var devPlan = Plan(dev, SlotAction.Set, 9);
        registry.BeforeWrite = () => Expect(dev.Execute(devPlan, true), JumpListSlotSettings.Outcome.Busy);
        Expect(general.Execute(generalPlan, true), JumpListSlotSettings.Outcome.Confirmed);
        registry.BeforeWrite = null;
        Expect(dev.Execute(devPlan, true), JumpListSlotSettings.Outcome.Changed);
        var undo = Plan(dev, SlotAction.Undo);
        registry.User = SlotValue.Dword(14);
        Expect(dev.Execute(undo, true), JumpListSlotSettings.Outcome.Changed);
        Require(registry.Writes == 1 && registry.User.Number == 14 && !dev.Read().CanUndo, "external change blocks undo");

        var beforeSave = Plan(dev, SlotAction.Set, 16);
        registry.ReadUserOverride = () =>
        {
            if (f.Store.Load()?.LastOperation.Status == SlotOperationStatus.Pending)
                registry.User = SlotValue.Dword(17);
            return registry.User;
        };
        Expect(dev.Execute(beforeSave, true), JumpListSlotSettings.Outcome.Changed);
        Require(registry.Writes == 1 && registry.User.Number == 17 &&
            f.Store.Load()?.LastOperation.Status == SlotOperationStatus.Aborted, "external change after backup blocks write");
    }

    private static void CheckFailures(string root)
    {
        var denied = new Fixture(Path.Combine(root, "backup"));
        Expect(denied.Controller.Execute(Plan(denied.Controller, SlotAction.Set, 10), true),
            JumpListSlotSettings.Outcome.Confirmed);
        using (File.Open(denied.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Expect(denied.Controller.Execute(Plan(denied.Controller, SlotAction.Set, 11), true),
                JumpListSlotSettings.Outcome.SaveFailed);
        }
        Require(denied.Registry.Writes == 1 && denied.Registry.User.Number == 10, "backup could not be replaced");
        var wrongUser = new JumpListSlotSettings(denied.Registry, new(denied.Path, "other-user"));
        Require(wrongUser.Read().JournalError is not null && wrongUser.Prepare(SlotAction.Set, 11) is null, "journal SID mismatch");

        var writer = new Fixture(Path.Combine(root, "write"));
        writer.Registry.BeforeWrite = () => throw new IOException("simulated registry write failure");
        Expect(writer.Controller.Execute(Plan(writer.Controller, SlotAction.Set, 12), true), JumpListSlotSettings.Outcome.Unknown);
        Require(writer.Store.Load()?.LastOperation is { Status: SlotOperationStatus.Unknown, Error: not null },
            "write failure recorded");

        var reader = new Fixture(Path.Combine(root, "readback"));
        reader.Registry.ReadUserOverride = () => reader.Registry.Writes == 0 ? reader.Registry.User : SlotValue.Failed("denied");
        Expect(reader.Controller.Execute(Plan(reader.Controller, SlotAction.Set, 13), true), JumpListSlotSettings.Outcome.Unknown);
        Require(reader.Store.Load()?.LastOperation.Readback?.State == SlotValueState.ReadFailed && reader.NewController().Read().Uncertain,
            "readback failure recorded and carried across restart");

        var changed = new Fixture(Path.Combine(root, "mismatched-readback"));
        changed.Registry.ReadUserOverride = () => changed.Registry.Writes == 0 ? changed.Registry.User : SlotValue.Dword(18);
        Expect(changed.Controller.Execute(Plan(changed.Controller, SlotAction.Set, 13), true), JumpListSlotSettings.Outcome.Unknown);
        Require(changed.Store.Load()?.LastOperation.Readback?.Number == 18, "mismatched readback recorded");

        var pending = new Fixture(Path.Combine(root, "interrupted"));
        FileStream? readerHandle = null;
        pending.Registry.BeforeWrite = () => readerHandle = File.Open(pending.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            Expect(pending.Controller.Execute(Plan(pending.Controller, SlotAction.Set, 14), true),
                JumpListSlotSettings.Outcome.Unknown);
        }
        finally { readerHandle?.Dispose(); }
        var afterRestart = pending.NewController();
        Require(afterRestart.Read() is { Uncertain: true, CanUndo: false } view && view.Values.User.Number == 14 &&
            view.Journal?.LastOperation.Status == SlotOperationStatus.Pending &&
            afterRestart.Prepare(SlotAction.Set, 15) is null && pending.Registry.Writes == 1,
            "pending journal and planned value do not establish success or trigger writes");
    }

    private static JumpListSlotSettings.Confirmation Plan(JumpListSlotSettings controller, SlotAction action, uint? input = null) =>
        controller.Prepare(action, input) ?? throw new InvalidOperationException($"No confirmation for {action}");

    private static void Expect(JumpListSlotSettings.Result result, JumpListSlotSettings.Outcome expected)
    {
        Require(result.Outcome == expected, $"expected {expected}, observed {result.Outcome}: {result.Detail}");
    }

    private static void Require(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
    }

    private sealed class Fixture(string root)
    {
        internal readonly FakeRegistry Registry = new();
        internal string Path { get; } = System.IO.Path.Combine(root, "slot-registry.json");
        internal JumpListSlotJournalStore Store => new(Path, "fixture-sid");
        internal JumpListSlotSettings Controller => NewController();
        internal JumpListSlotSettings NewController() => new(Registry, Store);
    }

    internal sealed class FakeRegistry : IJumpListSlotRegistry
    {
        internal SlotValue User = SlotValue.Missing;
        internal SlotValue SystemValue = SlotValue.Missing;
        internal Action? BeforeWrite;
        internal Func<SlotValue>? ReadUserOverride;
        internal int Writes;

        public SlotValue ReadUser() => ReadUserOverride?.Invoke() ?? User;
        public SlotValue ReadSystem() => SystemValue;
        public void WriteUser(SlotValue value)
        {
            Writes++;
            BeforeWrite?.Invoke();
            User = value;
        }
    }
}
#endif
