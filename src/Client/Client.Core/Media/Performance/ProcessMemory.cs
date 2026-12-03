using System.Diagnostics;

namespace Client.Core.Media;

/// <summary>What the process takes now, for the statistics of the media.</summary>
/// <param name="ResidentBytes">The physical memory of the process, shared pages included.</param>
/// <param name="HeapBytes">The .NET heap as the last collection left it.</param>
/// <param name="CommittedBytes">What the .NET heap holds of the system.</param>
/// <param name="Threads">Threads of the process, native ones included.</param>
public sealed record ProcessMemory(long ResidentBytes, long HeapBytes, long CommittedBytes, int Threads)
{
    public static ProcessMemory Read()
    {
        var gc = GC.GetGCMemoryInfo();
        using var process = Process.GetCurrentProcess();

        return new ProcessMemory(process.WorkingSet64, gc.HeapSizeBytes, gc.TotalCommittedBytes, CountThreads(process));
    }

    private static int CountThreads(Process process)
    {
        // Process.Threads reads the state of every thread; the names are enough for the count
        if (OperatingSystem.IsLinux() || OperatingSystem.IsAndroid())
        {
            try
            {
                return Directory.EnumerateDirectories("/proc/self/task").Count();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Read through the process below
            }
        }

        return process.Threads.Count;
    }
}
