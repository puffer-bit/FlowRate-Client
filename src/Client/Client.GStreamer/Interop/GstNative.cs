using System.Runtime.InteropServices;
using Gst.Interop;

namespace Client.GStreamer.Interop;

/// <summary>
/// Object properties read with exact reference counting.
/// </summary>
/// <remarks>
/// A leaked reference keeps a native object, and whatever it holds, until the wrapper is collected,
/// so these reads go to GObject directly, where a getter hands over exactly one reference, and the
/// caller decides whether a wrapper is made for it at all.
/// </remarks>
public static class GstNative
{
    // Not g_object_get: a variadic function cannot be bound as a fixed signature. Apple arm64 passes
    // variadic arguments on the stack rather than in registers, so GObject reads garbage there
    [DllImport(NativeLibraries.GObject)]
    private static extern void g_object_get_property(IntPtr instance,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string property, IntPtr value);

    [DllImport(NativeLibraries.GObject)]
    private static extern IntPtr g_value_init(IntPtr value, nint type);

    [DllImport(NativeLibraries.GObject)]
    private static extern void g_value_unset(IntPtr value);

    [DllImport(NativeLibraries.GObject)]
    private static extern int g_value_get_int(IntPtr value);

    [DllImport(NativeLibraries.GObject)]
    private static extern uint g_value_get_uint(IntPtr value);

    [DllImport(NativeLibraries.GObject)]
    private static extern ulong g_value_get_uint64(IntPtr value);

    [DllImport(NativeLibraries.GObject)]
    private static extern IntPtr g_value_dup_object(IntPtr value);

    [DllImport(NativeLibraries.GObject)]
    private static extern void g_object_unref(IntPtr instance);

    [DllImport(NativeLibraries.GStreamer)]
    private static extern IntPtr gst_object_get_path_string(IntPtr instance);

    [DllImport(NativeLibraries.GLib)]
    private static extern void g_free(IntPtr memory);

    [DllImport(NativeLibraries.GStreamer)]
    private static extern int gst_mini_object_is_writable(IntPtr miniObject);

    [DllImport(NativeLibraries.GStreamer)]
    private static extern int gst_buffer_map(IntPtr buffer, out Gst.MapInfo info, Gst.MapFlags flags);

    [DllImport(NativeLibraries.GStreamer)]
    private static extern void gst_buffer_unmap(IntPtr buffer, ref Gst.MapInfo info);

    // Fundamental GTypes, and the size of a GValue: { GType g_type; 16 bytes of data }
    private const nint IntType = 6 << 2;
    private const nint UIntType = 7 << 2;
    private const nint UInt64Type = 11 << 2;
    private const nint DoubleType = 15 << 2;
    private const nint ObjectType = 20 << 2;
    private const int ValueSize = 24;

    // GstMessage on a 64-bit system: the mini object (64 bytes), the type with its padding (8) and
    // the timestamp (8) come before the source
    private const int MessageSourceOffset = 80;

    /// <summary>
    /// A reference to the object in <paramref name="property"/>, to be given back with <see cref="Release"/>.
    /// </summary>
    /// <returns>Zero when the property holds no object.</returns>
    public static IntPtr GetObject(IntPtr instance, string property)
    {
        return Read(instance, property, ObjectType, g_value_dup_object);
    }

    /// <summary>
    /// The object in <paramref name="property"/> as a wrapper that owns one reference and gives it
    /// back when disposed.
    /// </summary>
    public static T? GetObject<T>(Gst.GObject.Object owner, string property) where T : Gst.GObject.Object
    {
        var handle = GetObject(owner.Handle, property);

        return handle == IntPtr.Zero ? null : Wrap<T>(handle);
    }

    // Takes over the reference in the handle, also when the object turns out to be of another type
    private static T? Wrap<T>(IntPtr handle) where T : Gst.GObject.Object
    {
        var wrapper = Gst.GObject.Object.FromNative(handle, Transfer.Full);

        if (wrapper is T typed)
            return typed;

        wrapper?.Dispose();
        return null;
    }

    /// <summary>
    /// An enumeration or integer property.
    /// </summary>
    public static int GetInt32(Gst.GObject.Object owner, string property)
    {
        return GetInt32(owner.Handle, property);
    }

    public static int GetInt32(IntPtr instance, string property)
    {
        return Read(instance, property, IntType, g_value_get_int);
    }

    public static uint GetUInt32(IntPtr instance, string property)
    {
        return Read(instance, property, UIntType, g_value_get_uint);
    }

    public static ulong GetUInt64(IntPtr instance, string property)
    {
        return Read(instance, property, UInt64Type, g_value_get_uint64);
    }

    // GObject converts the property into the requested type, an enumeration into an integer as well
    private static unsafe T Read<T>(IntPtr instance, string property, nint type, Func<IntPtr, T> get)
    {
        var storage = stackalloc byte[ValueSize];
        new Span<byte>(storage, ValueSize).Clear();
        var value = (IntPtr)storage;
        g_value_init(value, type);

        try
        {
            g_object_get_property(instance, property, value);

            return get(value);
        }
        finally
        {
            g_value_unset(value);
        }
    }

    /// <summary>
    /// The object that posted a message, without a wrapper and without a reference.
    /// </summary>
    public static IntPtr GetMessageSource(Gst.Message message) =>
        Marshal.ReadIntPtr(message.Handle, MessageSourceOffset);

    /// <summary>
    /// The path of an object in its pipeline, each with its type, e.g.
    /// "/GstPipeline:audio/GstBin:native_microphone/GstValve:gate", read without a wrapper.
    /// </summary>
    public static string GetPath(IntPtr instance)
    {
        if (instance == IntPtr.Zero)
            return string.Empty;

        var path = gst_object_get_path_string(instance);

        try
        {
            return Marshal.PtrToStringUTF8(path) ?? string.Empty;
        }
        finally
        {
            g_free(path);
        }
    }

    /// <summary>
    /// Maps a buffer for writing in place, without a wrapper: a wrapper holds a reference of its own,
    /// and a buffer with two references is not writable.
    /// </summary>
    /// <returns>False when the buffer is shared, and so must not be changed.</returns>
    public static bool TryMapWritable(IntPtr buffer, out Gst.MapInfo info)
    {
        info = default;

        return gst_mini_object_is_writable(buffer) != 0 &&
               gst_buffer_map(buffer, out info, Gst.MapFlags.Read | Gst.MapFlags.Write) != 0;
    }

    public static void Unmap(IntPtr buffer, ref Gst.MapInfo info) => gst_buffer_unmap(buffer, ref info);

    // GstBuffer on a 64-bit system: the mini object (64 bytes) and the pool (8) come before pts,
    // followed by dts, duration, offset and offset_end
    internal const int BufferPtsOffset = 72;
    private const int BufferDurationOffset = 88;
    private const int BufferOffsetOffset = 96;
    private const int BufferOffsetEndOffset = 104;

    /// <summary>Whether a buffer may be changed in place: only its holder references it.</summary>
    public static bool IsWritable(IntPtr buffer) => gst_mini_object_is_writable(buffer) != 0;

    /// <summary>Sets the presentation timestamp of a writable buffer, in nanoseconds.</summary>
    public static void SetPts(IntPtr buffer, long pts) => Marshal.WriteInt64(buffer, BufferPtsOffset, pts);

    /// <summary>The duration of a buffer in nanoseconds, or -1 when it has none.</summary>
    public static long GetDuration(IntPtr buffer) => ReadValid(buffer, BufferDurationOffset);

    /// <summary>The offset of a buffer (for raw audio, its first sample), or -1 when it has none.</summary>
    public static long GetOffset(IntPtr buffer) => ReadValid(buffer, BufferOffsetOffset);

    /// <summary>The offset past the end of a buffer, or -1 when it has none.</summary>
    public static long GetOffsetEnd(IntPtr buffer) => ReadValid(buffer, BufferOffsetEndOffset);

    // GST_CLOCK_TIME_NONE and GST_BUFFER_OFFSET_NONE are both the largest unsigned value
    private static long ReadValid(IntPtr buffer, int offset)
    {
        var value = (ulong)Marshal.ReadInt64(buffer, offset);

        return value > long.MaxValue ? -1 : (long)value;
    }

    public static void Release(IntPtr instance)
    {
        if (instance != IntPtr.Zero)
            g_object_unref(instance);
    }

    /// <summary>
    /// The largest number in a value that holds a GValueArray of doubles, or null when it holds none.
    /// </summary>
    /// <remarks>
    /// The binding has no wrapper for a GValueArray, so the array is read as the native struct
    /// <c>{ guint n_values; GValue *values; }</c>.
    /// </remarks>
    public static double? ReadLargestDouble(in Gst.GObject.Value arrayValue)
    {
        var array = arrayValue.GetBoxed();

        if (array == IntPtr.Zero)
            return null;

        var count = Marshal.ReadInt32(array);
        var values = Marshal.ReadIntPtr(array, IntPtr.Size);
        double? largest = null;

        for (var index = 0; index < count; index++)
        {
            var item = values + index * ValueSize;

            if (Marshal.ReadIntPtr(item) != DoubleType)
                continue;

            var number = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, IntPtr.Size));

            if (largest == null || number > largest)
                largest = number;
        }

        return largest;
    }
}
