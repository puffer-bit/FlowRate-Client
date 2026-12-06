using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using Client.Application.Ports;

namespace Client.Services.Platform;

/// <summary>
/// The playback streams of the other applications through libpulse, which PipeWire serves too: the sink inputs a
/// volume control shows. Each call waits for the server on the thread of the caller.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed unsafe partial class LinuxAppAudioMixer : IAppAudioMixer
{
    private const string Library = "libpulse.so.0";
    private const int ContextReady = 4;
    private const int ContextFailed = 5;
    private const int ContextTerminated = 6;
    private const int OperationRunning = 0;
    private const string IdPrefix = "sink-input:";

    private readonly Lock _lock = new();
    private readonly nint _mainloop;
    private readonly nint _context;
    private GCHandle _self;
    private readonly int _processId = Environment.ProcessId;

    // Filled by the callbacks of the operation in progress
    private readonly List<(AppAudioStream Stream, CVolume Volume)> _found = [];
    private bool _isSucceeded;
    // The channels of each stream as last read: a change keeps their balance
    private readonly Dictionary<uint, CVolume> _volumes = new();
    private bool _isDisposed;

    private LinuxAppAudioMixer()
    {
        _self = GCHandle.Alloc(this);
        try
        {
            Connect(out _mainloop, out _context);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void Connect(out nint mainloop, out nint context)
    {
        mainloop = 0;
        context = 0;
        mainloop = pa_threaded_mainloop_new();
        if (mainloop == 0)
            throw new InvalidOperationException("No PulseAudio main loop");

        context = pa_context_new(pa_threaded_mainloop_get_api(mainloop), "FlowRate");
        if (context == 0)
            throw new InvalidOperationException("No PulseAudio context");

        pa_context_set_state_callback(context, &OnStateChanged, GCHandle.ToIntPtr(_self));
        if (pa_context_connect(context, 0, 0, 0) < 0 || pa_threaded_mainloop_start(mainloop) < 0)
            throw new InvalidOperationException("Could not connect to PulseAudio");

        pa_threaded_mainloop_lock(mainloop);
        try
        {
            while (true)
            {
                var state = pa_context_get_state(context);
                if (state == ContextReady)
                    break;
                if (state is ContextFailed or ContextTerminated)
                    throw new InvalidOperationException("Could not connect to PulseAudio");
                pa_threaded_mainloop_wait(mainloop);
            }
        }
        finally
        {
            pa_threaded_mainloop_unlock(mainloop);
        }
    }

    /// <summary>Null when there is no sound server to talk to.</summary>
    public static LinuxAppAudioMixer? TryCreate()
    {
        try
        {
            return new LinuxAppAudioMixer();
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException
                                              or InvalidOperationException)
        {
            return null;
        }
    }

    public IReadOnlyList<AppAudioStream> GetStreams()
    {
        lock (_lock)
        {
            if (_isDisposed)
                return [];

            _found.Clear();
            pa_threaded_mainloop_lock(_mainloop);
            try { Wait(pa_context_get_sink_input_info_list(_context, &OnSinkInput, GCHandle.ToIntPtr(_self))); }
            finally { pa_threaded_mainloop_unlock(_mainloop); }

            _volumes.Clear();
            var streams = new List<AppAudioStream>(_found.Count);
            foreach (var (stream, volume) in _found)
            {
                _volumes[IndexOf(stream.Id)] = volume;
                streams.Add(stream);
            }

            return streams;
        }
    }

    public double? GetVolume(string streamId)
    {
        lock (_lock)
        {
            if (_isDisposed || !TryParse(streamId, out var index))
                return null;

            _found.Clear();
            pa_threaded_mainloop_lock(_mainloop);
            try { Wait(pa_context_get_sink_input_info(_context, index, &OnSinkInput, GCHandle.ToIntPtr(_self))); }
            finally { pa_threaded_mainloop_unlock(_mainloop); }
            if (_found.Count == 0)
            {
                _volumes.Remove(index);
                return null;
            }

            _volumes[index] = _found[0].Volume;
            return _found[0].Stream.Volume;
        }
    }

    public bool SetVolume(string streamId, double volume)
    {
        lock (_lock)
        {
            if (_isDisposed || !TryParse(streamId, out var index) || !_volumes.TryGetValue(index, out var current))
                return false;

            var target = Math.Clamp(volume, 0, 1);
            var loudest = Loudest(current);
            var next = current;
            for (var i = 0; i < current.Channels; i++)
            {
                var channel = loudest > 0 ? pa_sw_volume_to_linear(current.Values[i]) * target / loudest : target;
                next.Values[i] = pa_sw_volume_from_linear(channel);
            }

            _isSucceeded = false;
            pa_threaded_mainloop_lock(_mainloop);
            try { Wait(pa_context_set_sink_input_volume(_context, index, &next, &OnSuccess, GCHandle.ToIntPtr(_self))); }
            finally { pa_threaded_mainloop_unlock(_mainloop); }
            if (_isSucceeded)
                _volumes[index] = next;

            return _isSucceeded;
        }
    }

    /// <summary>Waits for the end of an operation. Called with the main loop locked.</summary>
    private void Wait(nint operation)
    {
        if (operation == 0)
            return;

        while (pa_operation_get_state(operation) == OperationRunning)
            pa_threaded_mainloop_wait(_mainloop);

        pa_operation_unref(operation);
    }

    private static double Loudest(CVolume volume)
    {
        var loudest = 0.0;
        for (var i = 0; i < volume.Channels; i++)
            loudest = Math.Max(loudest, pa_sw_volume_to_linear(volume.Values[i]));
        return loudest;
    }

    private static uint IndexOf(string streamId) => TryParse(streamId, out var index) ? index : uint.MaxValue;

    private static bool TryParse(string streamId, out uint index)
    {
        index = 0;
        return streamId.StartsWith(IdPrefix, StringComparison.Ordinal)
               && uint.TryParse(streamId.AsSpan(IdPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out index);
    }

    private static string? Property(nint proplist, string key) =>
        proplist == 0 ? null : Marshal.PtrToStringUTF8(pa_proplist_gets(proplist, key));

    private static LinuxAppAudioMixer? From(nint userdata) =>
        userdata == 0 ? null : GCHandle.FromIntPtr(userdata).Target as LinuxAppAudioMixer;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnStateChanged(nint context, nint userdata)
    {
        if (From(userdata) is { } mixer)
            pa_threaded_mainloop_signal(mixer._mainloop, 0);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnSinkInput(nint context, SinkInputInfo* info, int isLast, nint userdata)
    {
        if (From(userdata) is not { } mixer)
            return;

        if (isLast != 0 || info == null)
        {
            pa_threaded_mainloop_signal(mixer._mainloop, 0);
            return;
        }

        if (info->HasVolume == 0 || info->VolumeWritable == 0)
            return;

        if (int.TryParse(Property(info->Proplist, "application.process.id"), CultureInfo.InvariantCulture, out var pid)
            && pid == mixer._processId)
            return;

        var name = Property(info->Proplist, "application.process.binary")
                   ?? Property(info->Proplist, "application.name") ?? "";
        mixer._found.Add((new AppAudioStream(IdPrefix + info->Index.ToString(CultureInfo.InvariantCulture), name,
            Loudest(info->Volume)), info->Volume));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnSuccess(nint context, int success, nint userdata)
    {
        if (From(userdata) is not { } mixer)
            return;

        mixer._isSucceeded = success != 0;
        pa_threaded_mainloop_signal(mixer._mainloop, 0);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_isDisposed)
                return;
            _isDisposed = true;
        }

        if (_mainloop != 0)
            pa_threaded_mainloop_stop(_mainloop);
        if (_context != 0)
        {
            pa_context_disconnect(_context);
            pa_context_unref(_context);
        }
        if (_mainloop != 0)
            pa_threaded_mainloop_free(_mainloop);
        if (_self.IsAllocated)
            _self.Free();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SampleSpec
    {
        public int Format;
        public uint Rate;
        public byte Channels;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ChannelMap
    {
        public byte Channels;
        public fixed int Map[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CVolume
    {
        public byte Channels;
        public fixed uint Values[32];
    }

    /// <summary>pa_sink_input_info, up to its last field.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct SinkInputInfo
    {
        public uint Index;
        public nint Name;
        public uint OwnerModule;
        public uint Client;
        public uint Sink;
        public SampleSpec SampleSpec;
        public ChannelMap ChannelMap;
        public CVolume Volume;
        public ulong BufferUsec;
        public ulong SinkUsec;
        public nint ResampleMethod;
        public nint Driver;
        public int Mute;
        public nint Proplist;
        public int Corked;
        public int HasVolume;
        public int VolumeWritable;
        public nint Format;
    }

    [LibraryImport(Library)] private static partial nint pa_threaded_mainloop_new();
    [LibraryImport(Library)] private static partial nint pa_threaded_mainloop_get_api(nint mainloop);
    [LibraryImport(Library)] private static partial int pa_threaded_mainloop_start(nint mainloop);
    [LibraryImport(Library)] private static partial void pa_threaded_mainloop_stop(nint mainloop);
    [LibraryImport(Library)] private static partial void pa_threaded_mainloop_free(nint mainloop);
    [LibraryImport(Library)] private static partial void pa_threaded_mainloop_lock(nint mainloop);
    [LibraryImport(Library)] private static partial void pa_threaded_mainloop_unlock(nint mainloop);
    [LibraryImport(Library)] private static partial void pa_threaded_mainloop_wait(nint mainloop);
    [LibraryImport(Library)] private static partial void pa_threaded_mainloop_signal(nint mainloop, int waitForAccept);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint pa_context_new(nint api, string name);

    [LibraryImport(Library)]
    private static partial void pa_context_set_state_callback(nint context,
        delegate* unmanaged[Cdecl]<nint, nint, void> callback, nint userdata);

    [LibraryImport(Library)] private static partial int pa_context_connect(nint context, nint server, int flags, nint api);
    [LibraryImport(Library)] private static partial int pa_context_get_state(nint context);
    [LibraryImport(Library)] private static partial void pa_context_disconnect(nint context);
    [LibraryImport(Library)] private static partial void pa_context_unref(nint context);

    [LibraryImport(Library)]
    private static partial nint pa_context_get_sink_input_info_list(nint context,
        delegate* unmanaged[Cdecl]<nint, SinkInputInfo*, int, nint, void> callback, nint userdata);

    [LibraryImport(Library)]
    private static partial nint pa_context_get_sink_input_info(nint context, uint index,
        delegate* unmanaged[Cdecl]<nint, SinkInputInfo*, int, nint, void> callback, nint userdata);

    [LibraryImport(Library)]
    private static partial nint pa_context_set_sink_input_volume(nint context, uint index, CVolume* volume,
        delegate* unmanaged[Cdecl]<nint, int, nint, void> callback, nint userdata);

    [LibraryImport(Library)] private static partial int pa_operation_get_state(nint operation);
    [LibraryImport(Library)] private static partial void pa_operation_unref(nint operation);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint pa_proplist_gets(nint proplist, string key);

    [LibraryImport(Library)] private static partial double pa_sw_volume_to_linear(uint volume);
    [LibraryImport(Library)] private static partial uint pa_sw_volume_from_linear(double volume);
}
