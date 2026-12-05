using System;
using Client.Avalonia.Localization;
using ReactiveUI;

namespace Client.ViewModels.Dialogs;

/// <summary>How long a freeze lasts: until reinstated, or a while after which the server reinstates the user.</summary>
public sealed class FreezeFormVM : ReactiveObject
{
    public string[] Durations { get; } = [Strings.Get("freeze.duration.untilReinstated"),
        Strings.Get("freeze.duration.tenMinutes"), Strings.Get("ban.duration.hour"), Strings.Get("ban.duration.day"),
        Strings.Get("ban.duration.week"), Strings.Get("ban.duration.month")];

    public int DurationIndex { get; set; }

    /// <summary>Read when the box is answered, so the while starts then.</summary>
    public DateTimeOffset? ExpiresAt => DurationIndex switch
    {
        1 => DateTimeOffset.UtcNow.AddMinutes(10), 2 => DateTimeOffset.UtcNow.AddHours(1),
        3 => DateTimeOffset.UtcNow.AddDays(1), 4 => DateTimeOffset.UtcNow.AddDays(7),
        5 => DateTimeOffset.UtcNow.AddDays(30), _ => null
    };
}
