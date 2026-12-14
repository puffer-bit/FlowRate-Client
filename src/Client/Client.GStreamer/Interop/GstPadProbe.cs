using System.Runtime.InteropServices;
using Gst;

namespace Client.GStreamer.Interop;

/// <summary>
/// Native probes on the pads of an element. They run for every picture on a streaming thread, so they
/// go without the wrappers the binding makes for each call.
/// </summary>
internal static unsafe class GstPadProbe
{
    [DllImport(NativeLibraries.GStreamer)]
    private static extern IntPtr gst_element_get_static_pad(IntPtr element, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(NativeLibraries.GStreamer)]
    private static extern ulong gst_pad_add_probe(IntPtr pad, int mask,
        delegate* unmanaged<IntPtr, IntPtr, IntPtr, int> callback, IntPtr data,
        delegate* unmanaged<IntPtr, void> destroy);

    [DllImport(NativeLibraries.GStreamer)]
    private static extern void gst_object_unref(IntPtr instance);

    /// <summary>GST_PAD_PROBE_TYPE_BUFFER.</summary>
    public const int Buffer = 1 << 4;

    /// <summary>GST_PAD_PROBE_TYPE_QUERY_DOWNSTREAM, before the pad answers the query.</summary>
    public const int PushedQuery = 1 << 9 | 1 << 12;

    // GstPadProbeReturn
    public const int Drop = 0;
    public const int Ok = 1;
    public const int Handled = 4;

    /// <summary>Adds a probe that lives as long as the pad and keeps its target alive as long.</summary>
    /// <param name="target">What the callback works on, see <see cref="Target{T}"/>.</param>
    /// <returns>False when the element has no such pad.</returns>
    public static bool Attach(Element element, string padName, int mask,
        delegate* unmanaged<IntPtr, IntPtr, IntPtr, int> callback, object? target = null)
    {
        var pad = gst_element_get_static_pad(element.Handle, padName);

        if (pad == IntPtr.Zero)
            return false;

        gst_pad_add_probe(pad, mask, callback, GCHandle.ToIntPtr(GCHandle.Alloc(target)), &FreeHandle);
        gst_object_unref(pad);

        return true;
    }

    /// <summary>The target of a probe, out of the data its callback receives.</summary>
    public static T? Target<T>(IntPtr data) where T : class => GCHandle.FromIntPtr(data).Target as T;

    // Called when the pad drops the probe
    [UnmanagedCallersOnly]
    private static void FreeHandle(IntPtr data) => GCHandle.FromIntPtr(data).Free();
}
