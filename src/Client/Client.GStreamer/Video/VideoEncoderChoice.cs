using Gst;
using Client.Core.Settings;

namespace Client.GStreamer.Video;

/// <summary>
/// An encoder element and the properties that tune it for low-latency screen sharing.
/// </summary>
public sealed record VideoEncoderChoice(string Factory, IReadOnlyList<(string Name, string Value)> Properties, bool IsHardware,
    IReadOnlyList<CodecPropertyOverride>? Overrides = null)
{
    /// <summary>
    /// The element as a gst-launch fragment, e.g. "openh264enc bitrate=4000000 usage-type=screen".
    /// </summary>
    /// <param name="name">The name the element gets, or null for the one GStreamer gives it.</param>
    public string ToLaunchString(string? name = null) =>
        string.Join(' ', new[] { Factory, name == null ? null : $"name={name}" }
            .Concat(Properties.Select(p => $"{p.Name}={p.Value}")).OfType<string>());

    public Element? CreateElement(string? name)
    {
        var element = ElementFactory.Make(Factory, name);
        if (element == null)
            return null;

        // Converts the string like gst-launch does, so enum nicks work too
        foreach (var (propertyName, value) in Properties)
            Global.UtilSetObjectArg(element, propertyName, value);

        return element;
    }
}
