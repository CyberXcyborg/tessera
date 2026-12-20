using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Tessera.Storage;
using Tessera.UI;

namespace Tessera;

public sealed class App : Application
{
    static Bitmap? _logo;
    public static Bitmap Logo => _logo ??= new Bitmap(AssetLoader.Open(new Uri("avares://Tessera/Assets/tessera-256.png")));

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        foreach (var name in new[] { "MenuFlyoutPresenterBackground", "FlyoutPresenterBackground" }) Resources[name] = Look.Raised;
        foreach (var name in new[] { "MenuFlyoutPresenterBorderBrush", "FlyoutBorderThemeBrush" }) Resources[name] = Look.Line;
        Resources["MenuFlyoutItemBackgroundPointerOver"] = Look.Hover;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.MainWindow = Start();
        else if (ApplicationLifetime is IActivityApplicationLifetime phone)
        {
            phone.MainViewFactory = StartPhone;
            // Android may end the program at any time once it is in the background.
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime life)
            {
                life.Deactivated += (_, _) => _phone?.Pause();
                life.Activated += (_, _) => _ = _phone?.Sync?.Sync();
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    static MainView? _phone;

    /// <summary>Called again whenever Android makes a new screen for the running program.</summary>
    public static MainView StartPhone()
    {
        _phone?.Shut();
        _phone = new MainView(Config.Load());
        OpenLast(_phone);
        return _phone;
    }

    static bool OpenLast(MainView view)
    {
        ApplyTheme(view);
        return view.OpenPlace(view.Config.Places.FirstOrDefault(p => p.Folder == view.Config.Last) ?? view.Config.Places[0]);
    }

    /// <summary>Opens the last workspace, or a short notice when the program is already running.</summary>
    public static Window Start()
    {
        var window = new MainWindow(Config.Load());
        if (OpenLast(window.View)) return window;
        return new Window
        {
            Title = "Tessera", Width = 380, Height = 130, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = Look.Page,
            Content = Ui.Wrapped("Tessera is already open. Use the window that is there.", 15).With(t => (t.Margin, t.HorizontalAlignment) = (new(24), Avalonia.Layout.HorizontalAlignment.Center)),
        };
    }

    public static void ApplyTheme(MainView view)
    {
        var app = Current!;
        app.RequestedThemeVariant = view.Config.Theme switch { "light" => ThemeVariant.Light, "dark" => ThemeVariant.Dark, _ => ThemeVariant.Default };
        bool dark = app.ActualThemeVariant == ThemeVariant.Dark;
        if (dark == Look.Dark) return;
        Look.Apply(dark);
        view.Recolor();
    }
}
