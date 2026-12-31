namespace Client.Avalonia.Overlay.Preview;

/// <param name="FramerateLimit">How many frames per second the surface gets at most; the source is not held to it.</param>
/// <param name="IsDmaBuf">Frames stay in GPU memory; there is no fallback to system memory.</param>
/// <param name="IsCaptureOnly">The frames end in a fakesink, so nothing after the source can slow it down.</param>
/// <param name="CopiesBuffers">Copies each buffer of the source; only for system memory.</param>
internal sealed record PipeWireFeedOptions(int FramerateLimit, bool IsDmaBuf, bool IsCaptureOnly, bool CopiesBuffers);

/// <param name="Source">Frames per second the compositor gives.</param>
/// <param name="Delivered">Frames per second that reach the end of the pipeline.</param>
/// <param name="Caps">The negotiated format.</param>
internal sealed record PipeWireRates(double Source, double Delivered, string Caps);
