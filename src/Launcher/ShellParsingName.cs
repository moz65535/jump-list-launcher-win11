namespace Launcher;

internal static class ShellParsingName
{
    // This is an input boundary, not proof that the object is a folder. Shell resolves
    // the original name and its PIDL attributes decide whether it may be opened.
    internal static bool IsValid(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > SettingsValidation.MaximumTextLength ||
            name.Any(char.IsControl) || name != name.Trim()) return false;
        var parts = name.Split('\\');
        var root = parts[0];
        if (root.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            var alias = root[6..];
            if (alias.Length == 0 || alias != alias.Trim() ||
                alias.Any(c => !char.IsLetterOrDigit(c) && c is not (' ' or '_' or '-'))) return false;
        }
        else if (!root.StartsWith("::", StringComparison.Ordinal) ||
            !Guid.TryParseExact(root[2..], "B", out var id) || id == Guid.Empty) return false;
        // Child parsing names stay relative to the namespace root. Do not admit paths,
        // alternate streams, protocols, traversal, quoting or wildcard expansion here.
        return parts.Skip(1).All(part => part.Length != 0 && part == part.Trim() &&
            part is not ("." or "..") && !part.EndsWith('.') &&
            !part.Any(c => c is ':' or '/' or '"' or '<' or '>' or '|' or '?' or '*'));
    }
}
