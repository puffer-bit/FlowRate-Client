using System;
using Android.Content;
using Android.Content.PM;

namespace Client.Droid.Platform;

internal static class InstallSource
{
    private const string GooglePlay = "com.android.vending";

    /// <summary>
    /// Whether Google Play has installed the application. Asked from the system and not decided at the build: the
    /// package of GitHub is made from the same bundle.
    /// </summary>
    public static bool IsGooglePlay(Context context)
    {
        if (context.PackageManager is not { } packages || context.PackageName is not { } name)
            return false;

        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(30))
                return packages.GetInstallSourceInfo(name).InstallingPackageName == GooglePlay;

#pragma warning disable CA1422 // The only way before Android 11
            return packages.GetInstallerPackageName(name) == GooglePlay;
#pragma warning restore CA1422
        }
        catch (PackageManager.NameNotFoundException)
        {
            return false;
        }
    }
}
