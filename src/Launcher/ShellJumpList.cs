using System.Diagnostics;
using System.Windows;
using System.Windows.Shell;

namespace Launcher;

public sealed class ShellJumpList
{
    private readonly JumpList list = new() { ShowRecentCategory = false, ShowFrequentCategory = false };
    private readonly Application application;
    private readonly Action<string> log;
    private readonly List<JumpItemRejectionReason> rejected = [];

    public ShellJumpList(Application application, Action<string> log)
    {
        this.application = application;
        this.log = log;
        application.Dispatcher.VerifyAccess();
        list.JumpItemsRejected += (_, e) =>
        {
            for (var i = 0; i < e.RejectedItems.Count; i++)
            {
                rejected.Add(e.RejectionReasons[i]);
                log($"JumpItem rejected: {(e.RejectedItems[i] as JumpTask)?.Title}, reason={e.RejectionReasons[i]}");
            }
        };
        list.JumpItemsRemovedByUser += (_, e) =>
        {
            foreach (var item in e.RemovedItems)
                log($"JumpItem removed by user: {(item as JumpTask)?.Title ?? item.ToString()}");
        };
        // An unmodified empty list attaches without implicitly applying. Every update uses Apply.
        JumpList.SetJumpList(application, list);
    }

    public void Apply(IReadOnlyList<JumpTask> tasks)
    {
        application.Dispatcher.VerifyAccess();
        ApplyOnce(tasks, true);
        if (rejected.Count > 0 && rejected.All(reason => reason == JumpItemRejectionReason.InvalidItem))
        {
            log("JumpList retry without optional icons");
            ApplyOnce(tasks, false);
        }
        if (rejected.Count > 0 || list.JumpItems.Count != tasks.Count)
            throw new InvalidOperationException($"JumpList rejected items: rejected={rejected.Count}, accepted={list.JumpItems.Count}/{tasks.Count}. Shell state may be partial.");
    }

    private void ApplyOnce(IReadOnlyList<JumpTask> tasks, bool icons)
    {
        rejected.Clear();
        list.JumpItems.Clear();
        foreach (var task in tasks)
            list.JumpItems.Add(new JumpTask
            {
                Title = task.Title, Description = task.Description, ApplicationPath = task.ApplicationPath,
                Arguments = task.Arguments, WorkingDirectory = task.WorkingDirectory,
                IconResourcePath = icons ? task.IconResourcePath : null, IconResourceIndex = icons ? task.IconResourceIndex : -1
            });
        var elapsed = Stopwatch.StartNew();
        try { list.Apply(); }
        finally { log($"JumpList.Apply elapsed_ms={elapsed.Elapsed.TotalMilliseconds:F3}, accepted={list.JumpItems.Count}, rejected={rejected.Count}"); }
    }
}
