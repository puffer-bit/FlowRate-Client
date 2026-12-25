using Client.Application.Sessions.Hybrid;
using Xunit;

namespace Client.Application.Tests;

public sealed class VoiceTroubleTests
{
    [Theory]
    // One packet lost in silence
    [InlineData(40, 6, 5, false)]
    // The same at the start and at the end of speech
    [InlineData(23.1, 35, 5, false)]
    [InlineData(40.2, 9, 50, false)]
    // Speech with losses
    [InlineData(10, 50, 50, true)]
    [InlineData(4, 50, 50, false)]
    // Packets held up for 300 ms, and the burst after them
    [InlineData(30, 35, 50, true)]
    [InlineData(10, 65, 35, true)]
    public void VoiceIsInTroubleOnlyInSpeech(double concealed, double packets, double packetsBefore, bool isTrouble) =>
        Assert.Equal(isTrouble, MediaPerfJournal.IsVoiceConcealed(concealed, packets, packetsBefore));
}
