using Gst;

namespace Client.GStreamer.Interop;

/// <summary>
/// What an error or a warning on the bus of a pipeline tells.
/// </summary>
/// <param name="IsError">False for a warning, after which the pipeline goes on.</param>
/// <param name="Source">The path of the element that posted it, see <see cref="GstNative.GetPath"/>.</param>
/// <param name="Message">The text for the user of the library.</param>
/// <param name="Debug">Where it happened in the element, and often the real reason.</param>
public sealed record GstFailure(bool IsError, string Source, string Message, string? Debug)
{
    /// <summary>The types <see cref="From"/> reads.</summary>
    public const MessageType Types = MessageType.Error | MessageType.Warning;

    /// <param name="message">An error or a warning; it may be disposed afterwards.</param>
    public static GstFailure From(Message message)
    {
        var isError = message.Type == MessageType.Error;
        var (error, debug) = isError ? message.ParseError() : message.ParseWarning();

        return new GstFailure(isError, GstNative.GetPath(GstNative.GetMessageSource(message)), error.Message, debug);
    }

    /// <summary>Whether it comes from inside the bin of this name.</summary>
    public bool IsFromBin(string name) => Source.Contains($":{name}/", StringComparison.Ordinal);

    /// <summary>The whole of it on one line, for the log.</summary>
    public override string ToString() =>
        $"{(IsError ? "Error" : "Warning")} from {Source}: {Message}{(string.IsNullOrEmpty(Debug) ? "" : $" ({Debug})")}";
}
