using Client.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Client.Application.Attenuation;

/// <summary>
/// Lowers the streams of the other applications and of the system by a factor, and gives their volumes back.
/// A volume is given back only while it is still the one we set: a volume the user moved in the mixer meanwhile is
/// theirs and is left alone. What we lowered is written to the <see cref="AttenuationJournal"/> first, so that it
/// is given back at the next start after a crash.
/// </summary>
public sealed partial class SystemAudioAttenuator : IDisposable
{
    /// <summary>Two volumes closer than this are the same: the platforms round what they are given.</summary>
    public const double Tolerance = 0.01;

    /// <summary>How often the streams are listed again while lowered, to catch the ones that start meanwhile.</summary>
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(1);

    private readonly IAppAudioMixer? _mixer;
    private readonly AttenuationJournal _journal;
    private readonly ILogger<SystemAudioAttenuator> _logger;
    private readonly TimeProvider _time;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Lowered> _lowered = new();
    // Left by a crash and not given back yet, since their application did not play since
    private readonly List<AttenuationJournal.Entry> _pending = [];
    private HashSet<string> _excluded = new(StringComparer.OrdinalIgnoreCase);
    private long? _lastRefresh;
    private bool _isDisposed;

    /// <param name="mixer">Null on a platform whose other applications cannot be changed.</param>
    public SystemAudioAttenuator(IAppAudioMixer? mixer, AttenuationJournal journal,
        ILogger<SystemAudioAttenuator> logger, TimeProvider? time = null)
    {
        _mixer = mixer;
        _journal = journal;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    public bool IsSupported => _mixer != null;

    public void SetExcludedApps(IReadOnlyList<string> processNames)
    {
        var excluded = new HashSet<string>(processNames.Select(Normalize), StringComparer.OrdinalIgnoreCase);

        lock (_lock)
            _excluded = excluded;
    }

    /// <summary>Gives back the volumes a crash left lowered, from the journal. Called once at the start.</summary>
    public void Recover()
    {
        lock (_lock)
        {
            if (_mixer == null || _isDisposed)
                return;

            try
            {
                _pending.AddRange(_journal.Load());
                if (_pending.Count == 0)
                    return;

                RecoverPending(_mixer.GetStreams());
                SaveJournal();
            }
            catch (Exception exception)
            {
                LogFailed(exception);
            }
        }
    }

    /// <param name="factor">From 0 to 1; 1 gives every volume back.</param>
    public void Apply(double factor)
    {
        lock (_lock)
        {
            if (_mixer == null || _isDisposed)
                return;

            try
            {
                if (factor >= 1)
                    RestoreAll();
                else
                    Lower(_mixer, Math.Max(factor, 0));
            }
            catch (Exception exception)
            {
                LogFailed(exception);
            }
        }
    }

    /// <summary>Called under <see cref="_lock"/>.</summary>
    private void Lower(IAppAudioMixer mixer, double factor)
    {
        var isJournalChanged = false;
        var now = _time.GetTimestamp();

        if (_lastRefresh is not { } last || _time.GetElapsedTime(last, now) >= RefreshInterval)
        {
            _lastRefresh = now;
            var streams = mixer.GetStreams();
            isJournalChanged |= RecoverPending(streams);

            foreach (var stream in streams)
            {
                if (!_lowered.ContainsKey(stream.Id) && !IsExcluded(stream.ProcessName)
                    // Read again: a recovery just above may have given it back
                    && mixer.GetVolume(stream.Id) is { } volume)
                {
                    _lowered[stream.Id] = new Lowered(stream.Id, stream.ProcessName, volume);
                    isJournalChanged = true;
                }
            }
        }

        List<(Lowered Stream, double Volume)> changes = [];

        foreach (var stream in _lowered.Values.ToList())
        {
            if (stream.IsUserOwned)
                continue;

            var current = mixer.GetVolume(stream.Id);
            if (current is not { } volume)
            {
                _lowered.Remove(stream.Id);
                isJournalChanged = true;
                continue;
            }

            if (Math.Abs(volume - stream.Ours) > Tolerance)
            {
                // Moved in the mixer: the user's volume now, never given back by us
                stream.IsUserOwned = true;
                isJournalChanged = true;
                LogUserOwned(stream.ProcessName);
                continue;
            }

            if (IsExcluded(stream.ProcessName))
            {
                mixer.SetVolume(stream.Id, stream.Original);
                _lowered.Remove(stream.Id);
                isJournalChanged = true;
                continue;
            }

            var target = stream.Original * factor;
            if (target < stream.Floor)
            {
                stream.Floor = target;
                isJournalChanged = true;
            }

            if (Math.Abs(target - volume) > 1e-4)
                changes.Add((stream, target));
        }

        // Before a volume changes, so that a crash right after it still finds it
        if (isJournalChanged)
            SaveJournal();

        foreach (var (stream, volume) in changes)
        {
            if (mixer.SetVolume(stream.Id, volume))
                stream.Ours = volume;
            else
                _lowered.Remove(stream.Id);
        }
    }

    /// <summary>Called under <see cref="_lock"/>.</summary>
    private void RestoreAll()
    {
        if (_lowered.Count == 0)
            return;

        foreach (var stream in _lowered.Values)
        {
            if (stream.IsUserOwned)
                continue;

            if (_mixer!.GetVolume(stream.Id) is { } volume && Math.Abs(volume - stream.Ours) <= Tolerance)
                _mixer.SetVolume(stream.Id, stream.Original);
            else
                LogUserOwned(stream.ProcessName);
        }

        _lowered.Clear();
        _lastRefresh = null;
        SaveJournal();
    }

    /// <summary>
    /// Gives back the volumes of a crash whose streams play again: by the id, or else by the process, since an
    /// application that started again plays with a new stream at the volume the platform remembered for it. A
    /// volume outside of what we could have set was changed by someone else and is left. Called under
    /// <see cref="_lock"/>.
    /// </summary>
    private bool RecoverPending(IReadOnlyList<AppAudioStream> streams)
    {
        if (_pending.Count == 0)
            return false;

        foreach (var entry in _pending.ToList())
        {
            var match = streams.FirstOrDefault(stream => stream.Id == entry.StreamId);
            if (match.Id == null && entry.ProcessName.Length > 0)
                match = streams.FirstOrDefault(stream =>
                    string.Equals(Normalize(stream.ProcessName), Normalize(entry.ProcessName), StringComparison.OrdinalIgnoreCase));
            if (match.Id == null)
                continue;

            if (match.Volume >= entry.Floor - Tolerance && match.Volume < entry.Original - Tolerance)
            {
                _mixer!.SetVolume(match.Id, entry.Original);
                LogRecovered(entry.ProcessName);
            }

            _pending.Remove(entry);
        }

        return true;
    }

    /// <summary>Called under <see cref="_lock"/>.</summary>
    private void SaveJournal()
    {
        try
        {
            _journal.Save(_pending.Concat(_lowered.Values
                .Where(stream => !stream.IsUserOwned)
                .Select(stream => new AttenuationJournal.Entry(stream.Id, stream.ProcessName, stream.Original, stream.Floor))));
        }
        catch (Exception exception)
        {
            LogJournalFailed(exception);
        }
    }

    private bool IsExcluded(string processName) => processName.Length > 0 && _excluded.Contains(Normalize(processName));

    private static string Normalize(string processName)
    {
        var name = processName.Trim();
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    /// <summary>Gives every volume back, as the application closes.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            if (_isDisposed)
                return;

            try
            {
                if (_mixer != null)
                    RestoreAll();
            }
            catch (Exception exception)
            {
                LogFailed(exception);
            }

            _isDisposed = true;
        }

        _mixer?.Dispose();
    }

    private sealed class Lowered(string id, string processName, double original)
    {
        public string Id { get; } = id;
        public string ProcessName { get; } = processName;
        public double Original { get; } = original;
        /// <summary>The volume we set last.</summary>
        public double Ours { get; set; } = original;
        public double Floor { get; set; } = original;
        public bool IsUserOwned { get; set; }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not change the volume of other applications")]
    private partial void LogFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not write the attenuation journal")]
    private partial void LogJournalFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "The volume of {ProcessName} was changed by someone else and is left as it is")]
    private partial void LogUserOwned(string processName);

    [LoggerMessage(Level = LogLevel.Information, Message = "Gave back the volume of {ProcessName} lowered before a crash")]
    private partial void LogRecovered(string processName);
}
