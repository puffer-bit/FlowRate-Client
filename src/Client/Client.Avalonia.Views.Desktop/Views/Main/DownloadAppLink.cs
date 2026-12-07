using System;
using Avalonia;
using Avalonia.Controls;
using Client.Tools.AppInfo;

namespace Client.Views.Main;

/// <summary>
/// Opens the releases of the full application, as the browser version offers it: the button of the top bar and the
/// one of the browser mode notice do the same.
/// </summary>
internal static class DownloadAppLink
{
    public static void Open(Visual from) =>
        _ = TopLevel.GetTopLevel(from)?.Launcher.LaunchUriAsync(new Uri(AppInformation.DownloadUrl));
}
