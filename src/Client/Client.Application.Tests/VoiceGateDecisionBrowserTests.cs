using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Client.Core.Media;
using Client.Core.Settings;
using Xunit;

namespace Client.Application.Tests;

/// <summary>
/// The voice gate of the browser (wwwroot/media/voice-gate.js) is a copy of <see cref="VoiceGateDecision"/>
/// for the audio thread. Both take the same readings here, the JavaScript one run by node, and must open,
/// close and raise their threshold at the same readings.
/// </summary>
public sealed class VoiceGateDecisionBrowserTests
{
    private const double IntervalMs = 10;

    private sealed record Step(double TimeMs, double? PeakDb, VoiceGateOptions? Options, bool IsOpen);

    public static TheoryData<string> Scenarios => new() { "fixed", "adaptive", "changes" };

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task DecidesAsVoiceGateDecision(string scenario)
    {
        var (options, steps) = CreateScenario(scenario);

        var expected = RunCSharp(options, steps);
        var actual = await RunJavaScriptAsync(options, steps);

        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.True(expected[i].IsOpen == actual[i].IsOpen,
                $"{scenario}: step {i} at {steps[i].TimeMs} ms, C# {(expected[i].IsOpen ? "open" : "closed")}, JavaScript {(actual[i].IsOpen ? "open" : "closed")}");
            Assert.True(Math.Abs(expected[i].ThresholdDb - actual[i].ThresholdDb) < 1e-6,
                $"{scenario}: step {i} at {steps[i].TimeMs} ms, threshold C# {expected[i].ThresholdDb}, JavaScript {actual[i].ThresholdDb}");
        }
    }

    // Noise of a room with speech in bursts, a knock, silence and, for "changes", options that change on the way
    private static (VoiceGateOptions Options, List<Step> Steps) CreateScenario(string scenario)
    {
        var random = new Random(scenario.GetHashCode(StringComparison.Ordinal) & 0xFFFF);
        var options = new VoiceGateOptions(-40, IsAdaptiveThresholdEnabled: scenario == "adaptive");
        var steps = new List<Step>();
        var time = 1000.0;

        void Add(double peakDb)
        {
            steps.Add(new Step(time, peakDb, null, false));
            time += IntervalMs;
        }

        for (var round = 0; round < 6; round++)
        {
            // The room: a fan that gets louder each round
            for (var i = 0; i < 150; i++)
                Add(-70 + round * 6 + random.NextDouble() * 6 - 3);

            // A sentence: words with short pauses between them
            for (var word = 0; word < 5; word++)
            {
                for (var i = 0; i < 25; i++)
                    Add(-25 + random.NextDouble() * 10 - 5);
                for (var i = 0; i < 4 + random.Next(20); i++)
                    Add(-55 + random.NextDouble() * 6);
            }

            // A knock and true silence
            Add(-10);
            for (var i = 0; i < 30; i++)
                Add(double.NegativeInfinity);

            if (scenario == "changes")
            {
                var changed = new VoiceGateOptions(-48 + round * 4, IsAdaptiveThresholdEnabled: round % 2 == 1);
                steps.Add(new Step(time, null, changed, round % 3 == 0));
            }
        }

        return (options, steps);
    }

    private static List<(bool IsOpen, double ThresholdDb)> RunCSharp(VoiceGateOptions options, List<Step> steps)
    {
        var gate = new VoiceGateDecision(options);
        var results = new List<(bool, double)>();

        foreach (var step in steps)
        {
            var now = TimeSpan.FromMilliseconds(step.TimeMs);

            if (step.Options is { } changed)
                gate.SetOptions(changed, now, step.IsOpen);
            else
                gate.OnLevel(step.PeakDb!.Value, now);

            results.Add((gate.IsOpen, gate.EffectiveThresholdDb));
        }

        return results;
    }

    private static async Task<List<(bool IsOpen, double ThresholdDb)>> RunJavaScriptAsync(VoiceGateOptions options,
        List<Step> steps)
    {
        var module = new Uri(Path.Combine(AppContext.BaseDirectory, "Browser", "voice-gate.js")).AbsoluteUri;

        // Reads the scenario from standard input, writes "open threshold" per step
        var script = $$"""
            import { VoiceGateDecision } from '{{module}}';
            let input = '';
            for await (const chunk of process.stdin) input += chunk;
            const scenario = JSON.parse(input);
            const toOptions = o => ({ thresholdDb: o.t, isVoiceDetectionEnabled: false, isAdaptiveThresholdEnabled: o.a });
            const gate = new VoiceGateDecision(toOptions(scenario.options));
            const lines = [];
            for (const step of scenario.steps) {
                if (step.o) gate.setOptions(toOptions(step.o), step.t, step.open);
                else gate.onLevel(step.p === null ? -Infinity : step.p, step.t);
                lines.push(`${gate.isOpen ? 1 : 0} ${gate.effectiveThresholdDb}`);
            }
            process.stdout.write(lines.join('\n'));
            """;

        var input = JsonSerializer.Serialize(new
        {
            options = new { t = options.ThresholdDb, a = options.IsAdaptiveThresholdEnabled },
            steps = steps.Select(step => new
            {
                t = step.TimeMs,
                // JSON has no infinity: null is silence
                p = step.PeakDb is { } peak && double.IsFinite(peak) ? peak : (double?)null,
                o = step.Options is { } changed ? new { t = changed.ThresholdDb, a = changed.IsAdaptiveThresholdEnabled } : null,
                open = step.IsOpen
            })
        });

        var start = new ProcessStartInfo("node", ["--input-type=module", "-e", script])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8
        };

        Process process;
        try
        {
            process = Process.Start(start)!;
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            throw new InvalidOperationException("node is needed to run the voice gate of the browser", exception);
        }

        using (process)
        {
            await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();

            var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);

            Assert.True(process.ExitCode == 0, $"node failed: {await error}");

            return (await output).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split(' '))
                .Select(parts => (parts[0] == "1", double.Parse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture)))
                .ToList();
        }
    }
}
