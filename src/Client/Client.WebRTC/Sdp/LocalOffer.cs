using System.Globalization;
using Shared.Models.Media;
using Shared.Validation;

namespace Client.WebRTC.Sdp;

/// <summary>
/// An offer our own WebRTC engine made, read back: the sections in the order of their m-lines, with what
/// each offers to send. The SFU is told the streams of the new sections as they are (<see cref="OutboundOffer"/>),
/// since the client is the offerer of what it sends and keeps the SSRCs and payload types of its engine.
/// </summary>
public sealed class LocalOffer
{
    private LocalOffer(IReadOnlyList<OfferedSection> sections) => Sections = sections;

    public IReadOnlyList<OfferedSection> Sections { get; }

    public OfferedSection? Find(string mid) => Sections.FirstOrDefault(section => section.Mid == mid);

    /// <summary>Reads the sections of an SDP; lines it does not need are skipped.</summary>
    public static LocalOffer Parse(string sdp)
    {
        var sections = new List<SectionBuilder>();
        SectionBuilder? current = null;

        foreach (var rawLine in sdp.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');

            if (line.StartsWith("m=", StringComparison.Ordinal))
            {
                current = new SectionBuilder(line[2..].Split(' ', 2)[0]);
                sections.Add(current);
                continue;
            }

            if (current == null || !line.StartsWith("a=", StringComparison.Ordinal))
                continue;

            current.Read(line[2..]);
        }

        return new LocalOffer(sections.Select(section => section.Build()).ToList());
    }

    private sealed class SectionBuilder(string kind)
    {
        private readonly List<int> _order = [];
        private readonly Dictionary<int, (string Name, int ClockRate, int Channels)> _rtpMaps = [];
        private readonly Dictionary<int, string> _formats = [];
        private readonly List<RtpHeaderExtension> _extensions = [];
        private readonly List<string> _rids = [];
        private readonly List<uint> _ssrcs = [];
        private (uint Primary, uint Rtx)? _fid;
        private string _mid = "";
        private string _direction = "sendrecv";

        public void Read(string attribute)
        {
            var colon = attribute.IndexOf(':');
            var name = colon < 0 ? attribute : attribute[..colon];
            var value = colon < 0 ? "" : attribute[(colon + 1)..];

            switch (name)
            {
                case "mid":
                    _mid = value.Trim();
                    break;
                case "sendrecv" or "sendonly" or "recvonly" or "inactive":
                    _direction = name;
                    break;
                case "rtpmap":
                    ReadRtpMap(value);
                    break;
                case "fmtp":
                    if (SplitPayloadType(value) is { } format)
                        _formats[format.PayloadType] = format.Value;
                    break;
                case "extmap":
                    ReadExtension(value);
                    break;
                case "ssrc":
                    if (uint.TryParse(value.Split(' ', 2)[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ssrc) &&
                        !_ssrcs.Contains(ssrc))
                        _ssrcs.Add(ssrc);
                    break;
                case "ssrc-group":
                    ReadGroup(value);
                    break;
                case "rid":
                    // a=rid:<id> send ...
                    var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2 && parts[1] == "send")
                        _rids.Add(parts[0]);
                    break;
            }
        }

        private void ReadRtpMap(string value)
        {
            // <pt> <name>/<clock>[/<channels>]
            if (SplitPayloadType(value) is not { } map)
                return;

            var parts = map.Value.Split('/');
            if (parts.Length < 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var clockRate))
                return;

            var channels = parts.Length > 2 && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                ? count
                : 0;

            _rtpMaps[map.PayloadType] = (parts[0], clockRate, channels);
            _order.Add(map.PayloadType);
        }

        private void ReadExtension(string value)
        {
            // <id>[/<direction>] <uri> [<attributes>]
            var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
                return;

            if (int.TryParse(parts[0].Split('/')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                _extensions.Add(new RtpHeaderExtension { Id = id, Uri = parts[1] });
        }

        private void ReadGroup(string value)
        {
            // FID <primary> <rtx>
            var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (_fid == null && parts.Length == 3 && parts[0] == "FID" &&
                uint.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var primary) &&
                uint.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var rtx))
                _fid = (primary, rtx);
        }

        private static (int PayloadType, string Value)? SplitPayloadType(string value)
        {
            var space = value.IndexOf(' ');
            return space > 0 && int.TryParse(value.AsSpan(0, space), NumberStyles.None, CultureInfo.InvariantCulture, out var payloadType)
                ? (payloadType, value[(space + 1)..].Trim())
                : null;
        }

        public OfferedSection Build()
        {
            // The RTX payload types, by the payload type they repair (apt)
            var repairs = new Dictionary<int, int>();

            foreach (var payloadType in _order)
            {
                if (!_rtpMaps[payloadType].Name.Equals("rtx", StringComparison.OrdinalIgnoreCase) ||
                    !_formats.TryGetValue(payloadType, out var format))
                    continue;

                foreach (var parameter in format.Split(';'))
                {
                    var pair = parameter.Split('=', 2);
                    if (pair.Length == 2 && pair[0].Trim() == "apt" &&
                        int.TryParse(pair[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var apt))
                        repairs.TryAdd(apt, payloadType);
                }
            }

            var codecs = _order
                .Where(payloadType => !IsRepair(_rtpMaps[payloadType].Name))
                .Select(payloadType => new OfferedCodec
                {
                    MimeType = $"{kind}/{_rtpMaps[payloadType].Name}",
                    PayloadType = payloadType,
                    ClockRate = _rtpMaps[payloadType].ClockRate,
                    Channels = _rtpMaps[payloadType].Channels,
                    FormatParameters = _formats.GetValueOrDefault(payloadType, ""),
                    RtxPayloadType = repairs.GetValueOrDefault(payloadType)
                })
                .ToList();

            var ssrc = _fid?.Primary ?? (_ssrcs.Count > 0 ? _ssrcs[0] : 0);
            return new OfferedSection(_mid, kind, _direction, codecs, _extensions, ssrc, _fid?.Rtx ?? 0, _rids);
        }

        // What only carries or protects the packets of another codec
        private static bool IsRepair(string name) =>
            name.Equals("rtx", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("red", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("ulpfec", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("flexfec-03", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("CN", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("telephone-event", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>One section of a <see cref="LocalOffer"/>.</summary>
/// <param name="Kind">audio or video.</param>
/// <param name="Direction">sendonly, recvonly, sendrecv or inactive, as we offer it.</param>
/// <param name="Ssrc">The stream we send in it, 0 where we send none.</param>
/// <param name="RtxSsrc">Its RTX stream (ssrc-group FID), 0 for none.</param>
public sealed record OfferedSection(
    string Mid,
    string Kind,
    string Direction,
    IReadOnlyList<OfferedCodec> Codecs,
    IReadOnlyList<RtpHeaderExtension> HeaderExtensions,
    uint Ssrc,
    uint RtxSsrc,
    IReadOnlyList<string> Rids)
{
    // The codecs the SFU can carry; the others of our engine are left out of what it is told
    private static readonly string[] CarriedCodecs = ["opus", "VP8", "VP9", "H264", "AV1"];

    /// <summary>
    /// What the SFU is told of the stream of the section: the codecs it can carry and the header extensions,
    /// each within the limits of the protocol.
    /// </summary>
    public OutboundOffer ToOutboundOffer() => new()
    {
        Mid = Mid,
        SSRC = Ssrc,
        RtxSSRC = RtxSsrc,
        Codecs = Codecs
            .Where(codec => CarriedCodecs.Contains(RtpCodecName(codec.MimeType), StringComparer.OrdinalIgnoreCase) &&
                            codec.FormatParameters.Length <= Limits.FormatParametersMaxLength)
            .Take(Limits.OfferedCodecsMaxCount)
            .ToList(),
        HeaderExtensions = HeaderExtensions.Take(Limits.OfferedHeaderExtensionsMaxCount).ToList(),
        Rids = Rids.Take(Limits.RidsMaxCount).ToList()
    };

    private static string RtpCodecName(string mimeType) => mimeType[(mimeType.IndexOf('/') + 1)..];

    /// <summary>The id we offered an extension under, 0 where it is not offered.</summary>
    public int ExtensionId(string uri) => HeaderExtensions.FirstOrDefault(extension => extension.Uri == uri)?.Id ?? 0;

    /// <summary>The fmtp of an offered payload type, empty for none.</summary>
    public string FormatParametersOf(int payloadType) =>
        Codecs.FirstOrDefault(codec => codec.PayloadType == payloadType)?.FormatParameters ?? "";
}
