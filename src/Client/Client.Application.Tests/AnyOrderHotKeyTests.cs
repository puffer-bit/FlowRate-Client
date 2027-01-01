using Avalonia.Input;
using Client.Services.HotKeys;
using Xunit;

namespace Client.Application.Tests;

public sealed class AnyOrderHotKeyTests
{
    private readonly List<bool> _shiftHeld = [];
    private readonly AnyOrderHotKey _hotKey;

    public AnyOrderHotKeyTests()
    {
        _hotKey = new AnyOrderHotKey(new HotKeyGesture(KeyModifiers.Shift, PhysicalKey.Backquote), _shiftHeld.Add);
    }

    [Fact]
    public void ModifierFirst_Acts()
    {
        Assert.False(_hotKey.OnKey(PhysicalKey.ShiftLeft, true, KeyModifiers.None, KeyModifiers.Shift));
        Assert.True(_hotKey.OnKey(PhysicalKey.Backquote, true, KeyModifiers.Shift, KeyModifiers.Shift));
        // The game has that Shift already
        Assert.Equal([false], _shiftHeld);
    }

    [Fact]
    public void KeyFirst_ActsOnceTheModifierComes_AndKeepsItFromTheGame()
    {
        Assert.False(_hotKey.OnKey(PhysicalKey.Backquote, true, KeyModifiers.None, KeyModifiers.None));
        Assert.True(_hotKey.OnKey(PhysicalKey.ShiftLeft, true, KeyModifiers.None, KeyModifiers.Shift));
        Assert.False(_hotKey.OnKey(PhysicalKey.Backquote, false, KeyModifiers.Shift, KeyModifiers.Shift));
        Assert.Equal([true, false], _shiftHeld);
    }

    [Fact]
    public void ModifierAlone_DoesNothing_AfterTheKeyIsReleased()
    {
        _hotKey.OnKey(PhysicalKey.Backquote, true, KeyModifiers.None, KeyModifiers.None);
        _hotKey.OnKey(PhysicalKey.Backquote, false, KeyModifiers.None, KeyModifiers.None);

        Assert.False(_hotKey.OnKey(PhysicalKey.ShiftLeft, true, KeyModifiers.None, KeyModifiers.Shift));
    }

    [Fact]
    public void OtherModifiers_DoNotAct()
    {
        Assert.False(_hotKey.OnKey(PhysicalKey.Backquote, true, KeyModifiers.Control | KeyModifiers.Shift,
            KeyModifiers.Control | KeyModifiers.Shift));
        Assert.False(_hotKey.OnKey(PhysicalKey.AltLeft, true, KeyModifiers.None, KeyModifiers.Alt));
    }
}
