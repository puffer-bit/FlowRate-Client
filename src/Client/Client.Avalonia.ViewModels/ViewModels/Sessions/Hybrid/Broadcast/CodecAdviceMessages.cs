using System;
using System.Globalization;
using Client.Avalonia.Localization;
using Client.Core.Media;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>What is known of the encoders, in words.</summary>
public static class CodecAdviceMessages
{
    /// <param name="run">How the encoder coped before with a share like this; null when not known.</param>
    public static string Describe(string encoder, EncoderRun? run)
    {
        var text = Strings.Format(VideoElementNames.IsSoftware(encoder) ? "source.codec.encoder.cpu" : "source.codec.encoder.gpu",
            ("name", VideoElementNames.Of(encoder)));

        // Only a run it failed is worth telling of
        if (run is not { KeptUp: false })
            return text;

        var mode = string.Create(CultureInfo.InvariantCulture, $"{run.Height}p{run.Framerate}");

        return text + Environment.NewLine + Strings.Format("source.codec.run.fellBehind", ("mode", mode),
            ("percent", Math.Round(run.MissedShare * 100).ToString(CultureInfo.InvariantCulture)));
    }
}
