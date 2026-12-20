using Android.App;
using Android.Content.PM;
using Android.Runtime;
using Android.Views;
using Avalonia;
using Avalonia.Android;
using Avalonia.Media;

namespace Tessera.Droid;

[Application]
public class Program(nint handle, JniHandleOwnership transfer) : AvaloniaAndroidApplication<App>(handle, transfer)
{
    // Android's own emoji are COLRv1 outlines since version 13, which Skia shows here as black bars. This font has them as pictures.
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) => base.CustomizeAppBuilder(builder).WithInterFont()
        .With(new FontManagerOptions { FontFallbacks = [new FontFallback { FontFamily = new FontFamily("avares://Tessera/Fonts#Noto Color Emoji") }] });
}

// The program redraws itself after turning the phone or changing colours, so Android must not start it again for that.
[Activity(Label = "Tessera", Theme = "@style/Start", Icon = "@mipmap/icon", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTask, WindowSoftInputMode = SoftInput.AdjustNothing,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.UiMode | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Density | ConfigChanges.FontScale)]
public class MainActivity : AvaloniaMainActivity;
