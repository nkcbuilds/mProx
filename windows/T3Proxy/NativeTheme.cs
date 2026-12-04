using System.Runtime.InteropServices;

namespace T3Proxy;

internal static class NativeTheme
{
    [DllImport("dwmapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int SetWindowTheme(IntPtr window, string subApp, string? subId);
    internal static void Apply(Form form)
    {
        var enabled = 1;
        // Unsupported systems simply retain the standard native frame.
        DwmSetWindowAttribute(form.Handle, 20, ref enabled, sizeof(int));
        foreach (var control in Descendants(form).Where(c => c is ScrollableControl or DataGridView or TextBox or ListView))
        {
            void Dark(object? sender, EventArgs e) => SetWindowTheme(control.Handle, "DarkMode_Explorer", null);
            if (control.IsHandleCreated) Dark(null, EventArgs.Empty);
            control.HandleCreated += Dark;
        }
    }
    static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls) { yield return child; foreach (var nested in Descendants(child)) yield return nested; }
    }
}
