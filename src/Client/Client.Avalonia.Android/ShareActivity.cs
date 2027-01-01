using Android.App;
using Android.Content;
using Android.OS;

namespace Client.Droid;

/// <summary>
/// Takes what is shared from the system sheet and hands it to <see cref="MainActivity"/>. An activity of its own,
/// because the sheet starts it inside the task of the other application: a second main activity there would take the
/// only root view from the first one.
/// </summary>
[Activity(Label = "FlowRate", Theme = "@android:style/Theme.NoDisplay", Exported = true, NoHistory = true,
    ExcludeFromRecents = true, TaskAffinity = "")]
[IntentFilter([Intent.ActionSend, Intent.ActionSendMultiple], Categories = [Intent.CategoryDefault], DataMimeType = "*/*")]
public sealed class ShareActivity : Activity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        if (Intent is { Action: Intent.ActionSend or Intent.ActionSendMultiple } shared)
        {
            // The right to read the files goes on with the intent, and then lasts as long as the main activity
            var forwarded = new Intent(shared);
            forwarded.SetClass(this, typeof(MainActivity));
            forwarded.SetFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop | ActivityFlags.GrantReadUriPermission);
            try
            {
                StartActivity(forwarded);
            }
            catch (Java.Lang.SecurityException exception)
            {
                // The other application named a file it did not let us read
                Serilog.Log.Warning(exception, "Could not take what another application shared");
            }
        }

        Finish();
    }
}
