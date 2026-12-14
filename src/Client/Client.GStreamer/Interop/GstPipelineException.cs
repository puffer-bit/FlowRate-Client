using Gst;

namespace Client.GStreamer.Interop;

/// <summary>
/// A pipeline that did not start or failed while it ran.
/// </summary>
/// <param name="what">What could not be done, for whoever reads the message; the reason is added to it.</param>
/// <param name="failure">Null when the pipeline told no reason.</param>
public sealed class GstPipelineException(string what, GstFailure? failure)
    : InvalidOperationException(failure == null ? what : $"{what}: {failure.Message}")
{
    public GstFailure? Failure { get; } = failure;

    /// <summary>With the element and the details of the failure, for the log.</summary>
    public override string ToString() => Failure == null ? base.ToString() : $"{base.ToString()}\n{Failure}";
}
