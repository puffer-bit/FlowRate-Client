using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Android.Content;
using Android.Provider;
using Android.Webkit;
using AndroidX.Core.Content;
using Client.Services;
using Client.ViewModels.Sessions.Chat;
using Serilog;
using Shared.Validation;
using Uri = Android.Net.Uri;

namespace Client.Droid.Platform;

/// <summary>Reads what another application shared: a text, and files that stay where they are.</summary>
internal static class SharedContentReader
{
    /// <summary>Hands over what the intent shares, if it does.</summary>
    public static void Post(Context context, Intent? intent)
    {
        // Opened from the list of recent applications, the activity gets its first intent once more
        if (intent is not { Action: Intent.ActionSend or Intent.ActionSendMultiple }
            || intent.Flags.HasFlag(ActivityFlags.LaunchedFromHistory))
            return;

        var resolver = context.ApplicationContext!;
        // The names and sizes come from the other application, which may take its time
        _ = Task.Run(() =>
        {
            try
            {
                var content = Read(resolver, intent);
                Log.Information("Another application shared {FileCount} files, with a text: {HasText}",
                    content.Files.Count, content.Text != null);
                IncomingShares.Post(content);
            }
            catch (Exception exception)
            {
                Log.Warning(exception, "Could not read what another application shared");
                IncomingShares.Post(new SharedContent(null, []));
            }
        });
    }

    private static SharedContent Read(Context context, Intent intent)
    {
        var text = intent.GetCharSequenceExtra(Intent.ExtraText)?.ToString();
        if (string.IsNullOrWhiteSpace(text))
            text = intent.GetStringExtra(Intent.ExtraSubject);

        // One more than a message takes, so that the composer tells about the limit
        var files = UrisOf(intent).Where(uri => IsOfAnotherApp(context, uri)).Take(Limits.ChatAttachmentsMaxCount + 1)
            .Select(uri => ReadFile(context, uri)).OfType<PickedFile>().ToList();
        return new SharedContent(text, files);
    }

    private static IEnumerable<Uri> UrisOf(Intent intent)
    {
        var type = Java.Lang.Class.FromType(typeof(Uri));
        if (intent.Action == Intent.ActionSendMultiple)
            return IntentCompat.GetParcelableArrayListExtra(intent, Intent.ExtraStream, type)?.OfType<Uri>() ?? [];
        return IntentCompat.GetParcelableExtra(intent, Intent.ExtraStream, type) is Uri uri ? [uri] : [];
    }

    // Any application can name any address. A path, or a provider of our own, would be read with our rights and could
    // be a private file of this application
    private static bool IsOfAnotherApp(Context context, Uri uri) =>
        uri is { Scheme: ContentResolver.SchemeContent, Authority: { } authority }
        && context.PackageManager?.ResolveContentProvider(authority[(authority.LastIndexOf('@') + 1)..], 0)?.PackageName
            != context.PackageName;

    private static PickedFile? ReadFile(Context context, Uri uri)
    {
        var resolver = context.ContentResolver!;
        try
        {
            string? name = null;
            long? size = null;
            using (var cursor = resolver.Query(uri, [IOpenableColumns.DisplayName, IOpenableColumns.Size], null, null, null))
            {
                if (cursor?.MoveToFirst() == true)
                {
                    var nameColumn = cursor.GetColumnIndex(IOpenableColumns.DisplayName);
                    var sizeColumn = cursor.GetColumnIndex(IOpenableColumns.Size);
                    if (nameColumn >= 0)
                        name = cursor.GetString(nameColumn);
                    if (sizeColumn >= 0 && !cursor.IsNull(sizeColumn))
                        size = cursor.GetLong(sizeColumn);
                }
            }

            if (size is not > 0)
            {
                using var descriptor = resolver.OpenAssetFileDescriptor(uri, "r");
                size = descriptor?.Length;
            }

            // A size nobody knows cannot be uploaded
            if (size is not > 0)
                return null;

            return new PickedFile(NameOf(name, resolver.GetType(uri)), uri.ToString(), size.Value, () => Task.Run<Stream>(
                () => resolver.OpenInputStream(uri) ?? throw new IOException("The file cannot be opened.")));
        }
        catch (Exception exception)
        {
            Log.Warning(exception, "Could not read a shared file");
            return null;
        }
    }

    // What a file is the application tells by its extension
    private static string NameOf(string? name, string? mimeType)
    {
        name = Path.GetFileName(name?.Trim());
        if (string.IsNullOrEmpty(name))
            name = "file";
        return !Path.HasExtension(name) && MimeTypeMap.Singleton?.GetExtensionFromMimeType(mimeType) is { Length: > 0 } extension
            ? $"{name}.{extension}"
            : name;
    }
}
