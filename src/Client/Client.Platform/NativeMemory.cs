using System.Runtime.InteropServices;

namespace Client.Platform;

/// <summary>
/// What glibc keeps of the memory native libraries freed. It gives every thread an arena of its own, up to
/// eight per processor, and hardly ever returns what is free in them; the media runs dozens of threads.
/// Does nothing on other systems.
/// </summary>
public static class NativeMemory
{
    // malloc.h
    private const int ArenaMax = -8;

    private const int MaxArenas = 2;

    [DllImport("libc.so.6")]
    private static extern int mallopt(int parameter, int value);

    [DllImport("libc.so.6")]
    private static extern int malloc_trim(nuint pad);

    /// <summary>Must run before the threads of the native libraries start: an arena once made stays.</summary>
    public static void LimitArenas()
    {
        if (IsGlibc)
            Call(() => mallopt(ArenaMax, MaxArenas));
    }

    /// <summary>
    /// Returns the free memory of every arena to the system. Allocations of the other threads wait for
    /// it, so it is not for the time of a call.
    /// </summary>
    public static void Trim()
    {
        if (IsGlibc)
            Call(() => malloc_trim(0));
    }

    private static bool IsGlibc => OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid();

    private static void Call(Action function)
    {
        try
        {
            function();
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            // Another C library, such as musl
        }
    }
}
