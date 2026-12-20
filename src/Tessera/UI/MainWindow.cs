using Avalonia.Controls;
using Tessera.Storage;

namespace Tessera.UI;

/// <summary>The window on computers.</summary>
public sealed class MainWindow : Window
{
    public MainView View { get; }

    public MainWindow(Config config)
    {
        (Title, Width, Height, MinWidth, MinHeight) = ("Tessera", config.Width, config.Height, 560, 400);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        // Never larger than the screen; the title bar comes on top of the height.
        if (Screens.Primary is { } screen) (Width, Height) = (Math.Min(Width, screen.WorkingArea.Width / screen.Scaling), Math.Min(Height, screen.WorkingArea.Height / screen.Scaling - 40));
        Background = Look.Page;
        Icon = new WindowIcon(App.Logo);
        if (OperatingSystem.IsMacOS()) (ExtendClientAreaToDecorationsHint, ExtendClientAreaTitleBarHeightHint) = (true, 42);
        Content = View = new MainView(config, this);
        Closing += (_, _) =>
        {
            if (WindowState == WindowState.Normal) (config.Width, config.Height) = (Bounds.Width, Bounds.Height);
            View.Shut();
        };
    }
}
