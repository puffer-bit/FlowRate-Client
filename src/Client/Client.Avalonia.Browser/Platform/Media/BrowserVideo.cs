using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices.JavaScript;
using System.Text.Json;
using System.Threading.Tasks;
using Client.Core.Media;

namespace Client.Browser.Platform.Media;

/// <summary>
/// The imports of wwwroot/media/video.js: which codecs WebCodecs decodes here, on the GPU and on the CPU, as the
/// browser answered at start.
/// </summary>
internal static partial class BrowserVideo
{
    public const string ModuleName = "flowrate-video";

    /// <summary>Where the module is, from the folder of dotnet.js.</summary>
    public const string ModuleUrl = "../media/video.js";

    private static Dictionary<string, string[]> _decoders = [];

    /// <summary>Loads the module and asks the browser, before the settings and the sessions read the answer.</summary>
    public static async Task LoadAsync()
    {
        await JSHost.ImportAsync(ModuleName, ModuleUrl);
        await InitAsync();
        _decoders = Parse(DecodersJs());
    }

    /// <summary>The modes that decode <paramref name="codec"/> here, the GPU first.</summary>
    public static IReadOnlyList<string> GetDecoders(VideoCodec codec) => Get(codec.ToString());

    /// <summary>The modes that decode H.264 High here, the GPU first.</summary>
    public static IReadOnlyList<string> H264HighDecoders => Get("H264High");

    private static IReadOnlyList<string> Get(string name) =>
        _decoders.TryGetValue(name, out var modes) ? modes : [];

    private static Dictionary<string, string[]> Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.EnumerateObject().ToDictionary(codec => codec.Name,
                codec => codec.Value.EnumerateArray().Select(mode => mode.GetString())
                    .OfType<string>().Where(VideoElementNames.IsBrowserDecoder).ToArray());
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return [];
        }
    }

    [JSImport("init", ModuleName)]
    private static partial Task InitAsync();

    [JSImport("decoders", ModuleName)]
    private static partial string DecodersJs();
}
