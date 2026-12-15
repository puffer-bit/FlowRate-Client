namespace Client.GStreamer.Interop;

/// <summary>The system ended a running capture by itself, as for a window that was closed.</summary>
public sealed class CaptureStoppedException(string message) : InvalidOperationException(message);
