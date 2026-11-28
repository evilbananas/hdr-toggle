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
