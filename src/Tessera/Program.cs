using Avalonia;

namespace Tessera;

static class Program
{
    [STAThread]
    static void Main(string[] args) => Build().StartWithClassicDesktopLifetime(args);

    // Avalonia 12.2.2 draws with Metal by default, which left the window empty in about one of twenty starts. OpenGL never did in 192 starts.
    public static AppBuilder Build() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont()
        .With(new AvaloniaNativePlatformOptions { RenderingMode = [AvaloniaNativeRenderingMode.OpenGl, AvaloniaNativeRenderingMode.Software] });
}
