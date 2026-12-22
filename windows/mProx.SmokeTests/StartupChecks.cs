using System.ComponentModel;
using System.Runtime.InteropServices;
using MProx;

internal static class StartupChecks
{
    internal static void Run(Action<bool, string> check)
    {
        const string executable = @"C:\Program Files\mProx\mProx.exe";
        var dataRoots = new[] { @"C:\Users\Example User\AppData\Local\mProx\", @"C:\", @"\\server\share\" };
        foreach (var dataRoot in dataRoots)
        {
            var command = StartupRegistration.BuildCommand(executable, dataRoot);
            var arguments = Parse(command);
            var normalizedRoot = Path.GetFullPath(dataRoot);
            check(arguments.SequenceEqual(new[] { executable, "--daemon", "--data", normalizedRoot }),
                "startup command preserves executable and data paths with spaces, trailing separators, and volume roots");
            check(arguments.Length == 4 && new Store(arguments[3]).PipeName == new Store(dataRoot).PipeName,
                "startup retains the existing data profile's private control-pipe identity");
        }
        var root = dataRoots[0];
        var registered = StartupRegistration.BuildCommand(executable, root);
        check(StartupRegistration.Matches(registered, executable.ToUpperInvariant(), root.ToUpperInvariant()),
            "startup ownership accepts Windows path casing differences");
        check(!StartupRegistration.Matches(registered, @"C:\Other copy\mProx.exe", root) &&
            !StartupRegistration.Matches(registered, executable, @"C:\Other profile"),
            "a different app copy or data profile does not appear registered for startup");
        check(!StartupRegistration.Matches(null, executable, root) &&
            !StartupRegistration.Matches(registered + " --extra", executable, root) &&
            !StartupRegistration.Matches(registered.Replace("--daemon", "--DAEMON"), executable, root),
            "missing, modified, and incorrectly cased startup arguments are not mistaken for the current command");
    }

    static string[] Parse(string command)
    {
        var buffer = CommandLineToArgvW(command, out var count);
        if (buffer == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var arguments = new string[count];
            for (var index = 0; index < count; index++)
                arguments[index] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, index * IntPtr.Size)) ?? "";
            return arguments;
        }
        finally { _ = LocalFree(buffer); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CommandLineToArgvW(string commandLine, out int count);

    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr memory);
}
