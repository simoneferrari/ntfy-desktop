using Microsoft.Win32;

namespace NtfyDesktop.Features.Shell;

/// <summary>
/// Registers the per-user URL protocols: "ntfy-desktop://" for toast click activations
/// and "ntfy://" for ecosystem subscribe links (ntfy://host/topic). Both start this app
/// with the URL as its first argument. Mirrors the StartupManager pattern — HKCU only,
/// never HKLM, never elevation.
/// </summary>
public static class ProtocolRegistration
{
    public const string SCHEME = "ntfy-desktop";
    public const string NTFY_SCHEME = "ntfy";

    public static void Apply()
    {
        Register(SCHEME);
        Register(NTFY_SCHEME);
    }

    private static void Register(string scheme)
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath)) return;

            // HKCU\Software\Classes\<scheme>
            //   (default)        = "URL:Ntfy Desktop"
            //   URL Protocol     = ""
            //   shell\open\command\(default) = "<exe>" "%1"
            using var root = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{scheme}");
            root.SetValue(string.Empty, $"URL:{App.NAME}");
            root.SetValue("URL Protocol", string.Empty);

            using var cmd = root.CreateSubKey(@"shell\open\command");
            cmd.SetValue(string.Empty, $"\"{exePath}\" \"%1\"");
        }
        catch
        {
            // Registry write failure is non-fatal — the app just won't respond to
            // links for this scheme until the user re-launches with write access.
        }
    }
}
