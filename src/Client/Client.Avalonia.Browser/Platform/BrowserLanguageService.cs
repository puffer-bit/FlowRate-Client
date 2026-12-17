using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;
using Client.Services;

namespace Client.Browser.Platform;

/// <summary>
/// Applies the language as on the desktop and tells it to wwwroot/texts.js, so the screens the page draws before
/// the application starts (another tab owns the data, a newer version) speak it too. Only the code of the language
/// is kept there, outside the database, which it can be locked in.
/// </summary>
internal sealed partial class BrowserLanguageService : ILanguageService
{
    public const string ModuleName = "flowrate-texts";

    /// <summary>Where the module is, from the folder of dotnet.js.</summary>
    public const string ModuleUrl = "../texts.js";

    private readonly LanguageService _inner = new();

    public static async Task LoadAsync() => await JSHost.ImportAsync(ModuleName, ModuleUrl);

    public void Apply(string? code)
    {
        _inner.Apply(code);
        SetLanguage(code);
    }

    [JSImport("setLanguage", ModuleName)]
    private static partial void SetLanguage(string? code);
}
