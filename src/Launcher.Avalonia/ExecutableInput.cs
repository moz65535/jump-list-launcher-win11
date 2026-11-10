namespace Launcher.AvaloniaApp;
internal static class ExecutableInput
{
    internal static (string Target, string Arguments) Parse(string? text, string? currentArguments)
    {
        string value = (text ?? "").Trim(); string args = currentArguments ?? "";
        if (!value.StartsWith('"'))
        {
            if (value.Contains('"')) throw new ArgumentException("EXE パスと引数を別々に入力してください。");
            return (value, args);
        }
        int end = value.IndexOf('"', 1);
        if (end < 2) throw new ArgumentException("引用符を確認し、EXE パスと引数を別々に入力してください。");
        string target = value[1..end]; string tail = value[(end + 1)..];
        if (tail.Length > 0 && !char.IsWhiteSpace(tail[0])) throw new ArgumentException("EXE パスと引数を別々に入力してください。");
        if (tail.Trim().Length != 0)
        {
            if (args.Length != 0) throw new ArgumentException("引数欄が入力済みです。EXE パスと引数を別々に入力してください。");
            string incoming = tail.TrimStart();
            if (incoming.Contains("\\\"") || incoming.Count(c => c == '"') % 2 != 0)
                throw new ArgumentException("引数の引用符が曖昧です。EXE パスと引数を別々に入力してください。");
            args = incoming;
        }
        return (target, args);
    }
}
