using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using Client.Application.Ports;

namespace Client.Services.Platform;

/// <summary>
/// The audio sessions of the other applications on every active output device, through the WASAPI session manager:
/// the volumes the Windows volume mixer shows. A stream is one session identifier on one device, which is what
/// Windows remembers a volume by; the sessions that share it, such as the processes of one browser, change together.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class WindowsAppAudioMixer : IAppAudioMixer
{
    private const int RenderFlow = 0;
    private const uint ActiveState = 1;
    private const uint InProcessServer = 1;
    private const int ExpiredSession = 2;
    private const int SFalse = 1;
    private const string SystemSoundsName = "SystemSounds";

    private static readonly Guid DeviceEnumeratorClass = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid DeviceEnumeratorInterface = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid SessionManager2Interface = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    // Marks our changes in the notifications that the volume controls of Windows receive
    private static readonly Guid EventContext = new("6F3D2A6B-4C1E-4F7B-9B2A-5A3C1D7E8F90");

    private static readonly StrategyBasedComWrappers ComWrappers = new();

    private readonly int _processId = Environment.ProcessId;
    private Dictionary<string, List<ISimpleAudioVolume>> _volumes = new();

    public IReadOnlyList<AppAudioStream> GetStreams()
    {
        var volumes = new Dictionary<string, List<ISimpleAudioVolume>>();
        var streams = new List<AppAudioStream>();

        var enumerator = Create<IMMDeviceEnumerator>(DeviceEnumeratorClass, DeviceEnumeratorInterface);
        Check(enumerator.EnumAudioEndpoints(RenderFlow, ActiveState, out var devices));
        Check(devices.GetCount(out var deviceCount));

        for (uint d = 0; d < deviceCount; d++)
        {
            try
            {
                Check(devices.Item(d, out var device));
                Check(device.GetId(out var deviceId));
                var managerGuid = SessionManager2Interface;
                Check(device.Activate(in managerGuid, InProcessServer, 0, out var managerPointer));
                var manager = Wrap<IAudioSessionManager2>(managerPointer);
                Check(manager.GetSessionEnumerator(out var sessions));
                Check(sessions.GetCount(out var sessionCount));

                for (var s = 0; s < sessionCount; s++)
                {
                    try
                    {
                        Check(sessions.GetSession(s, out var control));
                        if (AddSession(deviceId, control, volumes) is { } stream)
                            streams.Add(stream);
                    }
                    catch (COMException)
                    {
                        // A session that ends while it is read
                    }
                }
            }
            catch (COMException)
            {
                // A device that goes away while it is read
            }
        }

        _volumes = volumes;
        return streams;
    }

    private AppAudioStream? AddSession(string deviceId, IAudioSessionControl control,
        Dictionary<string, List<ISimpleAudioVolume>> volumes)
    {
        Check(control.GetState(out var state));
        if (state == ExpiredSession)
            return null;

        var session = (IAudioSessionControl2)control;
        Check(session.GetProcessId(out var processId));
        var isSystem = session.IsSystemSoundsSession() != SFalse;
        if (!isSystem && processId == _processId)
            return null;

        Check(session.GetSessionIdentifier(out var identifier));
        var id = deviceId + "|" + identifier;
        var volume = (ISimpleAudioVolume)control;

        if (volumes.TryGetValue(id, out var group))
        {
            group.Add(volume);
            return null;
        }

        volumes[id] = [volume];
        Check(volume.GetMasterVolume(out var level));

        return new AppAudioStream(id, isSystem ? SystemSoundsName : ProcessName(processId), level);
    }

    public double? GetVolume(string streamId)
    {
        if (!_volumes.TryGetValue(streamId, out var group))
            return null;

        try
        {
            Check(group[0].GetMasterVolume(out var level));
            return level;
        }
        catch (COMException)
        {
            return null;
        }
    }

    public bool SetVolume(string streamId, double volume)
    {
        if (!_volumes.TryGetValue(streamId, out var group))
            return false;

        var level = (float)Math.Clamp(volume, 0, 1);
        var context = EventContext;
        var isSet = false;

        foreach (var session in group)
        {
            try
            {
                isSet |= session.SetMasterVolume(level, in context) >= 0;
            }
            catch (COMException)
            {
                // Gone: the other sessions of the group still count
            }
        }

        return isSet;
    }

    public void Dispose() => _volumes = new();

    private static string ProcessName(uint processId)
    {
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName;
        }
        catch (Exception)
        {
            return "";
        }
    }

    private static void Check(int result)
    {
        if (result < 0)
            Marshal.ThrowExceptionForHR(result);
    }

    private static T Create<T>(Guid classId, Guid interfaceId) where T : class
    {
        Check(CoCreateInstance(in classId, 0, InProcessServer, in interfaceId, out var pointer));
        return Wrap<T>(pointer);
    }

    private static T Wrap<T>(nint pointer) where T : class
    {
        try
        {
            return (T)ComWrappers.GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.None);
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid interfaceId,
        out nint pointer);

    // The interfaces below keep every method of their vtables in order; the ones never called take raw pointers

    [GeneratedComInterface]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    internal partial interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out nint device);
        [PreserveSig] int GetDevice(nint id, out nint device);
        [PreserveSig] int RegisterEndpointNotificationCallback(nint client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(nint client);
    }

    [GeneratedComInterface]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    internal partial interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    internal partial interface IMMDevice
    {
        [PreserveSig] int Activate(in Guid interfaceId, uint context, nint parameters, out nint pointer);
        [PreserveSig] int OpenPropertyStore(uint access, out nint properties);
        [PreserveSig] int GetId(out string id);
        [PreserveSig] int GetState(out uint state);
    }

    [GeneratedComInterface]
    [Guid("BFA971F1-4D5E-40BB-935E-967039BFBEE4")]
    internal partial interface IAudioSessionManager
    {
        [PreserveSig] int GetAudioSessionControl(nint sessionGuid, uint flags, out nint control);
        [PreserveSig] int GetSimpleAudioVolume(nint sessionGuid, uint flags, out nint volume);
    }

    [GeneratedComInterface]
    [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
    internal partial interface IAudioSessionManager2 : IAudioSessionManager
    {
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
        [PreserveSig] int RegisterSessionNotification(nint notification);
        [PreserveSig] int UnregisterSessionNotification(nint notification);
        [PreserveSig] int RegisterDuckNotification(nint sessionId, nint notification);
        [PreserveSig] int UnregisterDuckNotification(nint notification);
    }

    [GeneratedComInterface]
    [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
    internal partial interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl session);
    }

    [GeneratedComInterface]
    [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD")]
    internal partial interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out nint name);
        [PreserveSig] int SetDisplayName(nint name, nint eventContext);
        [PreserveSig] int GetIconPath(out nint path);
        [PreserveSig] int SetIconPath(nint path, nint eventContext);
        [PreserveSig] int GetGroupingParam(out Guid grouping);
        [PreserveSig] int SetGroupingParam(nint grouping, nint eventContext);
        [PreserveSig] int RegisterAudioSessionNotification(nint notification);
        [PreserveSig] int UnregisterAudioSessionNotification(nint notification);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
    internal partial interface IAudioSessionControl2 : IAudioSessionControl
    {
        [PreserveSig] int GetSessionIdentifier(out string identifier);
        [PreserveSig] int GetSessionInstanceIdentifier(out string identifier);
        [PreserveSig] int GetProcessId(out uint processId);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference(int optOut);
    }

    [GeneratedComInterface]
    [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8")]
    internal partial interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, in Guid eventContext);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute(int mute, in Guid eventContext);
        [PreserveSig] int GetMute(out int mute);
    }
}
