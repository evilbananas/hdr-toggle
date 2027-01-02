using Microsoft.Win32;
using Windows.Management.Deployment;

namespace HdrToggle;

/// <summary>
/// Xbox Game Bar answers Win + Alt + B itself, in a way no keyboard hook or setting can stop, so while it is
/// installed both it and HDR Toggle would switch HDR on every press. The Win + Alt + B option is only offered
/// without it. Removing it is per user and needs no admin rights; it can be reinstalled from the Microsoft Store.
/// </summary>
internal static class GameBar
{
    private const string FamilyName = "Microsoft.XboxGamingOverlay_8wekyb3d8bbwe";

    // With Game Bar gone, Windows still opens these links when the controller's Xbox button is pressed (and on
    // Win + G), and asks the user to find an app for them in the Store. A handler that does nothing stops that.
    // ms-gamebarservices is in Windows' GamePanel.exe; no popup has been seen for it, so it's here as a precaution.
    // systray.exe is a stub that ships with Windows and exits at once without a window.
    private static readonly string[] Links = ["ms-gamebar", "ms-gamingoverlay", "ms-gamebarservices"];
    private const string Marker = "HDRToggleSilenced";

    /// <summary>
    /// Silences Game Bar's links while it is uninstalled, and undoes that once it is back so they reach it again.
    /// Only keys marked as ours are undone. Left in place on uninstall: it's harmless, and the popups would return.
    /// </summary>
    public static void SilenceLinks(bool silence)
    {
        foreach (string link in Links)
        {
            try
            {
                if (silence) Silence(link);
                else Unsilence(link);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                Log.Write($"Could not {(silence ? "silence" : "restore")} {link} links: {ex.Message}");
            }
        }
    }

    private static void Silence(string link)
    {
        using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{link}");
        if (key.GetValue(Marker) is not null) return;
        key.SetValue("URL Protocol", "");
        key.SetValue("NoOpenWith", "");
        using (var command = key.CreateSubKey(@"shell\open\command"))
            command.SetValue("", $"\"{Environment.SystemDirectory}\\systray.exe\"");
        key.SetValue(Marker, 1);
        Log.Write($"Silenced {link} links while Game Bar isn't installed.");
    }

    private static void Unsilence(string link)
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{link}", writable: true);
        if (key?.GetValue(Marker) is null) return;
        key.DeleteSubKeyTree("shell", throwOnMissingSubKey: false);
        key.DeleteValue("NoOpenWith", throwOnMissingValue: false);
        key.DeleteValue(Marker);
        Log.Write($"Handed {link} links back to Game Bar.");
    }

    public static bool IsInstalled()
    {
        try
        {
            return new PackageManager().FindPackagesForUser(string.Empty, FamilyName).Any();
        }
        catch (Exception ex)
        {
            // Can't tell: assume it's gone, so the user's choice isn't blocked by a lookup failure.
            Log.Write($"Could not check whether Game Bar is installed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Uninstalls Game Bar for the current user.</summary>
    /// <returns>Null on success, otherwise a message for the user.</returns>
    public static async Task<string?> RemoveAsync()
    {
        try
        {
            var pm = new PackageManager();
            foreach (var package in pm.FindPackagesForUser(string.Empty, FamilyName).ToList())
            {
                var result = await pm.RemovePackageAsync(package.Id.FullName);
                if (result.ExtendedErrorCode is { } err && err.HResult != 0)
                    return $"Windows couldn't remove Game Bar: {result.ErrorText}";
            }
            Log.Write("Removed Game Bar.");
            return null;
        }
        catch (Exception ex)
        {
            Log.Write($"Removing Game Bar failed: {ex}");
            return $"Windows couldn't remove Game Bar: {ex.Message}";
        }
    }
}
