using System.Globalization;
using System.Text;

namespace Client.Application.Attenuation;

/// <summary>
/// The volumes of other applications that we lowered, kept on disk so that a crash does not leave them lowered:
/// the platforms remember the volume of an application across its restarts. Written before a volume is changed,
/// cleared once it is given back.
/// </summary>
public sealed class AttenuationJournal
{
    /// <param name="StreamId">The id of the stream, see <see cref="Ports.AppAudioStream"/>.</param>
    /// <param name="Original">The volume to give back.</param>
    /// <param name="Floor">The lowest volume we set: anything between it and the original is still ours.</param>
    public readonly record struct Entry(string StreamId, string ProcessName, double Original, double Floor);

    private readonly string _path;

    public AttenuationJournal(string path)
    {
        _path = path;
    }

    public IReadOnlyList<Entry> Load()
    {
        if (!File.Exists(_path))
            return [];

        List<Entry> entries = [];
        foreach (var line in File.ReadAllLines(_path, Encoding.UTF8))
        {
            // The id and the name may hold anything but tabs and line breaks, which are kept out of them
            var parts = line.Split('\t');
            if (parts.Length == 4
                && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var original)
                && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var floor))
                entries.Add(new Entry(parts[0], parts[1], original, floor));
        }

        return entries;
    }

    /// <summary>Replaces the whole journal at once: a crash in the middle leaves the previous one.</summary>
    public void Save(IEnumerable<Entry> entries)
    {
        var lines = entries.Select(entry => string.Join('\t', Clean(entry.StreamId), Clean(entry.ProcessName),
            entry.Original.ToString("R", CultureInfo.InvariantCulture),
            entry.Floor.ToString("R", CultureInfo.InvariantCulture))).ToList();

        if (lines.Count == 0)
        {
            Clear();
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var temporary = _path + ".tmp";
        File.WriteAllLines(temporary, lines, Encoding.UTF8);
        File.Move(temporary, _path, overwrite: true);
    }

    public void Clear()
    {
        if (File.Exists(_path))
            File.Delete(_path);
    }

    private static string Clean(string value) => value.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
}
