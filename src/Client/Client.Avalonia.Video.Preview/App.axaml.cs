using System.Linq;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Client.Avalonia.Styles.Theming;
using Client.Core.Settings.Themes;

namespace Client.Avalonia.Video.Preview;

public sealed class App : global::Avalonia.Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            SampleAvatars.Register();
            desktop.MainWindow = new MainWindow();
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Shows a theme as the client does: its resources replace the ones of the theme before.</summary>
    public static void ApplyTheme(ThemeDefinition theme)
    {
        if (Current is not { } app)
            return;

        var merged = app.Resources.MergedDictionaries;
        var current = merged.OfType<ThemeResources>().First();

        if (ReferenceEquals(current.Theme, theme))
            return;

        app.RequestedThemeVariant = theme.Brightness == ThemeBrightness.Light ? ThemeVariant.Light : ThemeVariant.Dark;
        merged[merged.IndexOf(current)] = new ThemeResources(theme);
    }
}
