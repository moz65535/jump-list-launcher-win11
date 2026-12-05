using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using ShellInterop.Core.JumpLists;

namespace Launcher.AvaloniaApp;

internal sealed record DirectLaunch(string Target, string Arguments, string WorkingDirectory,
    bool RunAsAdministrator, string? ShellParsingName, string? AppsFolderAumid, ItemIcon? CustomIcon,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null)
{
    internal static DirectLaunch From(OwnedLink link) => new(link.Target, link.Arguments,
        link.WorkingDirectory, link.RunAsAdministrator, link.ShellParsingName, link.AppsFolderAumid, link.CustomIcon, link.Name);

    internal string Token() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this)));

    internal Item ToItem(Guid id) => new()
    {
        Id = id, Kind = "Task", Name = Name ?? "", Target = Target, Arguments = Arguments,
        WorkingDirectory = WorkingDirectory, RunAsAdministrator = RunAsAdministrator,
        ShellParsingName = ShellParsingName, AppsFolderAumid = AppsFolderAumid, CustomIcon = CustomIcon
    };
}

internal sealed record DirectShellPlan(Guid ListId, string Revision, JumpListDefinition Normal,
    JumpListDefinition Alternative, IReadOnlyDictionary<string, DirectLaunch> Launches, IReadOnlyDictionary<string, string> RemovalIds,
    IReadOnlyDictionary<string, (string Target, string? ShellName, ItemIcon? CustomIcon, string? AppsFolderAumid)> Icons,
    bool Replay = false);

internal sealed record DirectPublishedEntry(string Title, string Arguments, string? IconPath, int IconIndex,
    string? ApplicationPath = null, string? Key = null, string? Description = null, string? WorkingDirectory = null)
{
    internal JumpTaskDefinition ToTask() => new()
    {
        Title = Title, Arguments = Arguments, ApplicationPath = ApplicationPath!, IconResourcePath = IconPath!,
        IconResourceIndex = IconIndex, Description = Description, WorkingDirectory = WorkingDirectory
    };
}
internal sealed record DirectPublishedBlock(string? Category, DirectPublishedEntry?[] Entries);

internal static class DirectShellProjection
{
    internal const string RunVerb = "--direct-run-item";
    internal const string Previous = "--direct-previous";
    internal const string Next = "--direct-next";

    internal static DirectShellPlan Build(DirectSettingsSnapshot saved, Guid id, string appId, string executable,
        string scope, IReadOnlySet<string> excluded, IEnumerable<string>? historical = null)
    {
        if (saved.Revision is null || !Path.IsPathFullyQualified(executable) || !Guid.TryParseExact(scope, "N", out _))
            throw new InvalidDataException("保存済み設定または発行識別子が不正です。");
        saved.Settings.Validate();
        var list = saved.Settings.JumpLists.FirstOrDefault(list => list.Id == id)
            ?? throw new InvalidDataException("対象 JumpList がありません。");

        var launches = new Dictionary<string, DirectLaunch>(StringComparer.Ordinal);
        var icons = new Dictionary<string, (string, string?, ItemIcon?, string?)>(StringComparer.Ordinal);
        JumpTaskDefinition Task(string title, string arguments) =>
            new() { Title = title, ApplicationPath = executable, Arguments = arguments, IconResourcePath = executable };

        string Key(OwnedEntry entry) => entry.Id.ToString("N");
        bool Visible(OwnedEntry entry) => !excluded.Contains(Key(entry));
        string Arguments(OwnedLink link, DirectLaunch launch) => $"{RunVerb} {scope} {Key(link)} {launch.Token()}";
        JumpTaskDefinition Link(OwnedLink link)
        {
            var launch = DirectLaunch.From(link);
            string arguments = Arguments(link, launch);
            launches.Add(arguments, launch);
            icons.Add(arguments, (link.Target, link.ShellParsingName, link.CustomIcon, link.AppsFolderAumid));
            return Task(link.Name, arguments);
        }

        var removalIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var activeArguments = new HashSet<string>(StringComparer.Ordinal);
        JumpDestinationDefinition Destination(OwnedLink item)
        {
            var link = Link(item);
            var arguments = link.Arguments!;
            activeArguments.Add(arguments);
            string matchKey = MatchKey(arguments);
            removalIds.Add(matchKey, Key(item));
            return new() { Key = matchKey, Link = link };
        }

        var categories = list.Categories.Select(category => new JumpCategoryDefinition
        {
            Name = category.Name,
            Destinations = category.Items.OfType<OwnedLink>().Where(Visible).Select(Destination).ToArray()
        }).Where(category => category.Destinations.Count > 0).ToArray();

        var userTasks = Normalize(list.Tasks.Items.Where(Visible).Select(entry => entry is OwnedLink link
            ? JumpListEntry.ForTask(Link(link)) : JumpListEntry.Separator()));
        var fixedTasks = new[]
        {
            JumpListEntry.ForTask(Task("前のJumpList", $"{Previous} {scope}")),
            JumpListEntry.ForTask(Task("次のJumpList", $"{Next} {scope}")),
            JumpListEntry.ForTask(Task("JumpList Launcherを開く", "--activate"))
        };
        var substitute = categories.Select(category => category.Destinations
            .Select(destination => JumpListEntry.ForKeyedTask(destination.Key, destination.Link)).ToArray());
        var matchOnly = new List<JumpDestinationMatch>();
        var hiddenArguments = list.Categories.SelectMany(category => category.Items.OfType<OwnedLink>())
            .Where(item => !Visible(item))
            .Select(item => Arguments(item, DirectLaunch.From(item)));
        foreach (var arguments in hiddenArguments.Concat(historical ?? []).Distinct(StringComparer.Ordinal))
        {
            if (activeArguments.Contains(arguments)) continue;
            string matchKey = MatchKey(arguments);
            removalIds.Add(matchKey, arguments.Split(' ')[2]);
            matchOnly.Add(new(matchKey, arguments, executable));
        }
        var tracking = new JumpRemovedDestinationTracking
        {
            ExcludedDestinationKeys = removalIds.Where(pair => excluded.Contains(pair.Value)).Select(pair => pair.Key).ToArray(),
            MatchOnly = matchOnly
        };
        var normal = JumpListDefinition.FromEntriesWithCategories(appId,
            Join([userTasks, fixedTasks]), categories, tracking);
        var alternative = JumpListDefinition.FromEntriesWithCategories(appId,
            Join([userTasks, .. substitute, fixedTasks]), [], null);
        return new(id, saved.Revision, normal.WithPrivacyFallbackEntries(alternative.Entries), alternative, launches, removalIds, icons);
    }

    internal static string MatchKey(string arguments) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(arguments)));

    internal static DirectPublishedBlock[] Describe(JumpListDefinition definition, IReadOnlyList<JumpListEntry?>? tasks = null)
    {
        static DirectPublishedEntry Entry(JumpTaskDefinition link, string? key) =>
            new(link.Title, link.Arguments, link.IconResourcePath, link.IconResourceIndex,
                link.ApplicationPath, key, link.Description, link.WorkingDirectory);

        return [
            new(null, (tasks ?? definition.Entries).Select(entry => entry?.Task is { } task ? Entry(task, entry.Key) : null).ToArray()),
            .. definition.Categories.Select(category => new DirectPublishedBlock(category!.Name,
                category.Destinations.Select(destination => Entry(destination.Link, destination.Key)).ToArray()))
        ];
    }

    internal static bool SameBlocks(DirectPublishedBlock[] expected, DirectPublishedBlock[] actual) =>
        expected.Length == actual.Length && expected.Zip(actual).All(pair =>
            pair.First.Category == pair.Second.Category && pair.First.Entries.SequenceEqual(pair.Second.Entries));

    internal static bool MatchesEffective(DirectPublishedBlock[] expected, DirectPublishedBlock[] actual,
        JumpRemovedDestinationTracking tracking, bool allowExcludedTasks)
    {
        if (!allowExcludedTasks) return SameBlocks(expected, actual);
        if (expected is not [{ Category: null } planned] || actual is not [{ Category: null } committed])
            return false;

        // Compare surviving links. ShellInterop owns separator normalization and the
        // committed sequence (including separators) is persisted as returned.
        return planned.Entries.OfType<DirectPublishedEntry>()
            .Where(entry => entry.Key is null || !tracking.ExcludedDestinationKeys.Contains(entry.Key))
            .SequenceEqual(committed.Entries.OfType<DirectPublishedEntry>());
    }

    private static JumpListEntry[] Normalize(IEnumerable<JumpListEntry> entries)
    {
        var result = new List<JumpListEntry>();
        bool separatorPending = false;
        foreach (var entry in entries)
        {
            if (entry.IsSeparator)
            {
                separatorPending = result.Count > 0;
                continue;
            }
            if (separatorPending) result.Add(JumpListEntry.Separator());
            result.Add(entry);
            separatorPending = false;
        }
        return result.ToArray();
    }

    private static JumpListEntry[] Join(IEnumerable<JumpListEntry[]> blocks)
    {
        var result = new List<JumpListEntry>();
        foreach (var block in blocks)
        {
            if (block.Length == 0) continue;
            if (result.Count > 0) result.Add(JumpListEntry.Separator());
            result.AddRange(block);
        }
        return result.ToArray();
    }
}
