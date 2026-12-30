using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Provider;
using Client.Droid.Platform.Media;
using Client.Mobile.Platform;
using Serilog;

namespace Client.Droid.Platform;

/// <summary>What the shared mobile views get of Android.</summary>
internal sealed class AndroidMobilePlatform : IMobilePlatform
{
    public string AppVersion => ApplicationDetails.Version;

    public string SystemDescription => ApplicationDetails.SystemDescription;

    public ICallAudioRoutes CallAudio => AndroidCallAudioRouter.Instance;

    public void Exit(bool removeFromRecents)
    {
        if (removeFromRecents)
            MainActivity.Current?.FinishAndRemoveTask();
        else
            MainActivity.Current?.Finish();
    }

    public bool DismissTextMenu() => NativeTextMenu.TryDismissActive();

    public void ShowSelectableText(string text) => NativeMessageText.Show(text);

    public void HapticTick() => Haptics.Tick();

    public void SetLandscape(bool landscape)
    {
        if (MainActivity.Current is { } activity)
            activity.RequestedOrientation = landscape ? ScreenOrientation.SensorLandscape : ScreenOrientation.Unspecified;
    }

    // Before Android 14 the permission of the manifest is enough
    public bool CanShowCallsFullScreen =>
        !System.OperatingSystem.IsAndroidVersionAtLeast(34)
        || global::Android.App.Application.Context.GetSystemService(Context.NotificationService)
            is not NotificationManager notifications
        || notifications.CanUseFullScreenIntent();

    public void OpenFullScreenCallSettings()
    {
        if (!System.OperatingSystem.IsAndroidVersionAtLeast(34) || MainActivity.Current is not { } activity)
            return;

        try
        {
            activity.StartActivity(new Intent(Settings.ActionManageAppUseFullScreenIntent,
                global::Android.Net.Uri.Parse($"package:{activity.PackageName}")));
        }
        catch (ActivityNotFoundException exception)
        {
            Log.ForContext<AndroidMobilePlatform>().Warning(exception, "The phone has no settings of full-screen calls");
        }
    }

    public void ShareText(string text, string title)
    {
        if (MainActivity.Current is not { } activity)
            return;

        var send = new Intent(Intent.ActionSend);
        send.SetType("text/plain");
        send.PutExtra(Intent.ExtraText, text);
        activity.StartActivity(Intent.CreateChooser(send, title));
    }

    public System.Threading.Tasks.Task<string?> ScanQrCodeAsync() => QrScanner.ScanAsync();
}
