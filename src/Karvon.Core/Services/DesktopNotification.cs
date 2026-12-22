using System.Diagnostics;

namespace Karvon.Services;

/// <summary>
/// A notification of the desktop's (notify-send on Linux), for what the window itself cannot show. Only once Karvon
/// Studio has started (<see cref="IsOn"/>): a test does not put one on the screen.
/// </summary>
public static class DesktopNotification
{
    public static bool IsOn { get; set; }

    public static void Show(string title, string body)
    {
        if (!IsOn || !OperatingSystem.IsLinux())
            return;
        try
        {
            var start = new ProcessStartInfo("notify-send") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "--app-name=Karvon Studio", "--urgency=critical", title, body })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // No notify-send: errors.log has it.
        }
    }
}
