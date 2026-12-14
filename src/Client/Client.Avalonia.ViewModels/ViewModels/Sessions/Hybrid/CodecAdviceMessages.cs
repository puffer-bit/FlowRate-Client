using System;
using System.Globalization;
using Client.Avalonia.Localization;
using Client.Core.Media;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>The recommended codec and what is known of the encoders, in words.</summary>
public static class CodecAdviceMessages
{
    public static string Get(CodecAdvice advice, bool isCamera)
    {
        var reason = advice.Reason switch
        {
            CodecAdviceReason.HighFramerate => Strings.Get("source.codec.reason.highFramerate"),
            CodecAdviceReason.Hardware => Strings.Get("source.codec.reason.hardware"),
            CodecAdviceReason.OtherFellBehind => Other("source.codec.reason.otherFellBehind"),
            CodecAdviceReason.OtherUnavailable => Other("source.codec.reason.otherUnavailable"),
            _ => Strings.Get(isCamera ? "source.codec.reason.camera" : "source.codec.reason.usual")
        };

        return Strings.Format("source.codec.advice", ("codec", advice.Codec.DisplayName()), ("reason", reason));

        string Other(string key) => Strings.Format(key, ("codec", advice.Other?.DisplayName() ?? ""));
    }

    /// <param name="run">How the encoder coped before with a share like this; null when not known.</param>
    public static string Describe(string encoder, EncoderRun? run)
    {
        var text = Strings.Format(VideoElementNames.IsSoftware(encoder) ? "source.codec.encoder.cpu" : "source.codec.encoder.gpu",
            ("name", VideoElementNames.Of(encoder)));

        if (run == null)
            return text;

        var mode = string.Create(CultureInfo.InvariantCulture, $"{run.Height}p{run.Framerate}");

        return text + Environment.NewLine + (run.KeptUp
            ? Strings.Format("source.codec.run.keptUp", ("mode", mode))
            : Strings.Format("source.codec.run.fellBehind", ("mode", mode),
                ("percent", Math.Round(run.MissedShare * 100).ToString(CultureInfo.InvariantCulture))));
    }
}
