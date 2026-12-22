using AwA.Arc;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.UI;

namespace Kapsel.Desktop;

public static class Program
{
    public static int Main(string[] args)
    {
        using var builder = Configure(AwAppBuilder.Create()
            .UseGpuRenderer(!args.Contains("--software")));
        return builder.RunApplication(new KapselApp(args.FirstOrDefault(a => a != "--software")), args);
    }

    public static AwAppBuilder Configure(AwAppBuilder builder)
    {
        AwAUI.Localization.LocalizationManager.Default = ArcLocalization.CreateManager(ArcCulture.Get("zh-CN"), ArcCulture.EnUs, typeof(FileDropzone).Assembly);
        ArcTheme.Register();
        ArcBundleControls.Register();
        ArcTheme.Apply(t => t.Accent("#2457C5").Compact().CornerScale(0.65));
        using var css = new StreamReader(typeof(Program).Assembly.GetManifestResourceStream("Workbench.css")!);
        return builder.UseStyleSheet(css.ReadToEnd(), "Workbench.css")
            .ConfigureHost((host, ctx) =>
            {
                ArcTheme.Attach(host.Root);
                if (ctx.Platform.GetService<IAppearancePreference>() is { } theme)
                    ArcTheme.SetDark(host.Root, theme.PrefersDark);
            });
    }
}

public sealed class KapselApp(string? path) : Application
{
    public override void OnFrameworkInitializationCompleted()
    {
        if (Lifetime is not DesktopApplicationLifetime desktop) return;
        var window = new Window(new WindowOptions
        {
            Title = "Kapsel",
            Size = new Size(1320, 816),
            MinWidth = 830,
            MinHeight = 580,
            StartupLocation = WindowStartupLocation.CenterScreen
        })
        { Content = new MainPage { InitialPath = path } };
        desktop.MainWindow = window;
    }
}
