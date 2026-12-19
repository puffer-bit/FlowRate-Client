using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices.JavaScript;
using System.Text.Json;
using System.Threading.Tasks;
using Client.Core.Media;

namespace Client.Browser.Platform.Media;

/// <summary>
/// The imports of wwwroot/media/video.js: which codecs the browser receives and decodes itself, and which it encodes,
/// as its receivers and senders said at start. The browser picks its decoder and encoder alone: there is nothing to
/// choose.
/// </summary>
internal static partial class BrowserVideo
{
    public const string ModuleName = "flowrate-video";

    /// <summary>Where the module is, from the folder of dotnet.js.</summary>
    public const string ModuleUrl = "../media/video.js";

    private static HashSet<string> _codecs = [];
    private static HashSet<string> _encoders = [];

    /// <summary>Loads the module and asks the browser, before the settings and the sessions read the answer.</summary>
    public static async Task LoadAsync()
    {
        await JSHost.ImportAsync(ModuleName, ModuleUrl);
        await InitAsync();
        _codecs = Parse(CodecsJs());
        _encoders = Parse(EncodersJs());
    }

    /// <summary>Whether the browser encodes <paramref name="codec"/> and can capture a screen to send in it.</summary>
    public static bool Encodes(VideoCodec codec) => _encoders.Contains(codec.ToString());

    /// <summary>Whether the browser decodes <paramref name="codec"/>.</summary>
    public static bool Decodes(VideoCodec codec) => _codecs.Contains(codec.ToString());

    /// <summary>Whether the browser decodes H.264 High.</summary>
    public static bool DecodesH264High => _codecs.Contains("H264High");

    private static HashSet<string> Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.EnumerateArray().Select(codec => codec.GetString()).OfType<string>().ToHashSet();
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return [];
        }
    }

    [JSImport("init", ModuleName)]
    private static partial Task InitAsync();

    [JSImport("codecs", ModuleName)]
    private static partial string CodecsJs();

    [JSImport("encoders", ModuleName)]
    private static partial string EncodersJs();
}
