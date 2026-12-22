using System.Runtime.InteropServices;

namespace MProx;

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
        ApplyControls(form);
    }
    internal static void ApplyControls(Control root)
    {
        foreach (var control in Descendants(root).Prepend(root).Where(c => c is ScrollableControl or DataGridView or TextBox or ListView or ScrollBar))
        {
            if (control.IsHandleCreated) SetWindowTheme(control.Handle, "DarkMode_Explorer", null);
            control.HandleCreated -= Dark;
            control.HandleCreated += Dark;
        }
    }
    static void Dark(object? sender, EventArgs e) { if (sender is Control control) SetWindowTheme(control.Handle, "DarkMode_Explorer", null); }
    static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls) { yield return child; foreach (var nested in Descendants(child)) yield return nested; }
    }
}
