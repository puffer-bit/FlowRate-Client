using Client.Core.Media;

namespace Client.Analyzers.Streams;

/// <summary>A stage a picture goes through on this device.</summary>
public enum StreamDelayStage
{
    /// <summary>From its first packet to it leaving the transport.</summary>
    Receive,

    /// <summary>Waiting for the decoder.</summary>
    DecoderQueue,
    Decode,

    /// <summary>Waiting for its place on the screen.</summary>
    Present,
    Encode,

    /// <summary>Waiting in the transport before it is sent.</summary>
    SendQueue,

    /// <summary>Its packets leaving one after another.</summary>
    Pacer
}

/// <summary>
/// What a picture spends on this device: from its first packet to it being shown for a watched stream, from the
/// encoder taking it to it leaving for our own. The way over the network is not in it.
/// </summary>
public sealed record StreamDelay(IReadOnlyList<(StreamDelayStage Stage, double Ms)> Stages)
{
    public double TotalMs => Stages.Sum(stage => stage.Ms);

    /// <returns>Null while nothing of it is measured.</returns>
    public static StreamDelay? Of(StreamPerf? stream, FrameStats? frames)
    {
        var stages = new List<(StreamDelayStage, double)>();

        if (stream?.IsOwn == true)
        {
            if (stream.Encoder is not { EncodeMs.IsEmpty: false } encoder)
                return null;

            stages.Add((StreamDelayStage.Encode, encoder.EncodeMs.P50Ms));

            if (stream.Send is { } send)
            {
                stages.Add((StreamDelayStage.SendQueue, send.QueueMs?.AverageMs ?? 0));
                stages.Add((StreamDelayStage.Pacer, send.PacerMs));
            }

            return new StreamDelay(stages);
        }

        if (stream?.Receive is { } receive)
        {
            // Where libwebrtc or the browser decodes itself, its processing ends with the decoded picture: the
            // decode is a stage of its own below, so it is taken out here not to be counted twice
            var receiveMs = receive.WaitMs is { IsEmpty: false } wait ? wait.AverageMs
                : receive.DecodeMs is { } ownDecodeMs ? Math.Max(0, receive.ProcessingMs - ownDecodeMs)
                : receive.ProcessingMs;
            stages.Add((StreamDelayStage.Receive, receiveMs));
        }

        if (stream?.Decoder is { DecodeMs.IsEmpty: false } decoder)
        {
            stages.Add((StreamDelayStage.DecoderQueue, decoder.QueueMs.P50Ms));
            stages.Add((StreamDelayStage.Decode, decoder.DecodeMs.P50Ms));
        }
        else if (stream?.Receive?.DecodeMs is { } decodeMs)
        {
            stages.Add((StreamDelayStage.Decode, decodeMs));
        }

        if (stages.Count == 0)
            return null;

        stages.Add((StreamDelayStage.Present, frames?.WaitMs ?? 0));
        return new StreamDelay(stages);
    }
}
