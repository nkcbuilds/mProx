namespace MProx;

internal static class StartupRegistration
{
    const string Arguments = " --daemon --data ";

    internal static string BuildCommand(string executablePath, string dataRoot)
    {
        var executable = QuotePath(Path.GetFullPath(executablePath));
        var data = QuotePath(Path.GetFullPath(dataRoot));
        return executable + Arguments + data;
    }

    internal static bool Matches(string? command, string executablePath, string dataRoot)
    {
        if (command is null) return false;
        var executable = QuotePath(Path.GetFullPath(executablePath));
        var data = QuotePath(Path.GetFullPath(dataRoot));
        return command.Length == executable.Length + Arguments.Length + data.Length &&
            command.StartsWith(executable, StringComparison.OrdinalIgnoreCase) &&
            command.AsSpan(executable.Length, Arguments.Length).SequenceEqual(Arguments.AsSpan()) &&
            command.EndsWith(data, StringComparison.OrdinalIgnoreCase);
    }

    static string QuotePath(string path)
    {
        if (path.Contains('"')) throw new ArgumentException("Startup paths cannot contain quotation marks.", nameof(path));
        return "\"" + path + new string('\\', path.Length - path.TrimEnd('\\').Length) + "\"";
    }
}
