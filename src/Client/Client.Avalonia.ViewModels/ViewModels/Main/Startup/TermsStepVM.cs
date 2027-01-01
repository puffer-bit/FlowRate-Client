using System.Globalization;
using System.Threading.Tasks;
using Client.Application.Settings;

namespace Client.ViewModels.Main;

/// <summary>
/// The terms of use and the privacy policy. Asked once on a device, and again when the terms have changed since.
/// </summary>
public sealed class TermsStepVM(StartupMarks marks) : StartupStepVM
{
    /// <summary>The version of the published terms; raised only when everybody has to accept them anew.</summary>
    public const int CurrentVersion = 1;

    private const string MarkName = "terms-accepted";

    public override bool IsNeeded =>
        !int.TryParse(marks.Read(MarkName), NumberStyles.None, CultureInfo.InvariantCulture, out var accepted)
        || accepted < CurrentVersion;

    public override Task SaveAsync() => marks.SaveAsync(MarkName, CurrentVersion.ToString(CultureInfo.InvariantCulture));
}
