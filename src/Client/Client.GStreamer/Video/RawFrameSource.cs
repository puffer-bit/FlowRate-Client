using System.Diagnostics;
using System.Globalization;
using Client.Application.Ports;
using Client.GStreamer.Interop;
using Gst;

namespace Client.GStreamer.Video;

/// <summary>
/// A live source of the pictures of a <see cref="RawVideoInput"/>, pushed through appsrc at its frame rate: the
/// picture written last is sent again while the host writes none, so the encoder can always answer the keyframe
/// request of a viewer who just came. Black until the first picture.
/// </summary>
internal sealed class RawFrameSource : IDisposable
{
    private const string ElementName = "raw";

    private readonly Element _source;
    private readonly RawVideoInput _input;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _stop = new();

    private RawFrameSource(Element source, RawVideoInput input)
    {
        _source = source;
        _input = input;
        _thread = new Thread(Run) { IsBackground = true, Name = "raw_video" };
    }

    public static VideoSource? Create(RawVideoInput input)
    {
        var format = input.Format switch
        {
            RawVideoFormat.Rgba => "RGBx",
            RawVideoFormat.I420 => "I420",
            _ => "BGRx"
        };

        var bin = Global.ParseBinFromDescription(string.Format(CultureInfo.InvariantCulture,
            "appsrc name={0} is-live=true do-timestamp=true format=time " +
            "caps=\"video/x-raw,format={1},width={2},height={3},framerate={4}/1,pixel-aspect-ratio=1/1\" ! videoconvert",
            ElementName, format, input.Width, input.Height, input.Framerate), true);

        if (bin?.GetByName(ElementName) is not { } source)
        {
            bin?.Dispose();
            return null;
        }

        var raw = new RawFrameSource(source, input);
        raw._thread.Start();

        return new VideoSource(bin, raw);
    }

    private void Run()
    {
        var interval = TimeSpan.FromSeconds(1.0 / _input.Framerate);
        var black = Black(_input);
        var clock = Stopwatch.StartNew();
        long sent = 0;

        while (!_stop.IsSet)
        {
            var wait = interval * sent - clock.Elapsed;

            if (wait > TimeSpan.Zero)
            {
                _stop.Wait(wait);
                continue;
            }

            // A pause of the machine is not made up for with a burst of the same picture
            if (-wait > interval * 4)
                sent = (long)(clock.Elapsed / interval);

            // Refused until the pipeline plays and after it stops; the next picture is tried again
            using (var buffer = Gst.Buffer.NewMemdup(_input.TakeFrame() ?? black))
                GstApp.PushBuffer(_source, buffer);

            sent++;
        }
    }

    private static byte[] Black(RawVideoInput input)
    {
        var frame = new byte[input.FrameSize];

        // Y at 16 and U, V at 128 is black; zeroed RGB is black already
        if (input.Format == RawVideoFormat.I420)
        {
            var luma = input.Width * input.Height;
            frame.AsSpan(0, luma).Fill(16);
            frame.AsSpan(luma).Fill(128);
        }

        return frame;
    }

    public void Dispose()
    {
        _stop.Set();

        if (Thread.CurrentThread == _thread)
            return;

        _thread.Join();
        _source.Dispose();
    }
}
