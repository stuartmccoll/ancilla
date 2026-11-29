using Ancilla.App.Platforms;
using Ancilla.App.SignIn;
using Ancilla.Core;
using Ancilla.UI.Services;
using Microsoft.Extensions.Configuration;

namespace Ancilla.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureMauiHandlers(h => h.AddHandler<SignInView, SignInViewHandler>());

        // Only the token is read from the environment, as the web host does; the folder settings keep
        // their defaults. It signs in whoever runs the app, which on a desktop is just you.
        // A concrete Dictionary: CsWinRT rejects a collection expression for an IEnumerable target.
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["HALO_SPARTAN_TOKEN"] = Environment.GetEnvironmentVariable("HALO_SPARTAN_TOKEN"),
        });

        builder.Services.AddMauiBlazorWebView();
#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
#endif

        builder.Services.AddAncilla(builder.Configuration);
        // One window, one player: the session lives as long as the app.
        builder.Services.AddSingleton<HaloSession>();
        builder.Services.AddSingleton<IThemePreference, SettingsThemePreference>();
        builder.Services.AddSingleton<IFileExport, DownloadsFileExport>();
        builder.Services.AddSingleton<IClipboardWriter, SystemClipboard>();
        builder.Services.AddSingleton<IFolderOpener, SystemFolderOpener>();
        // halowaypoint.com's own sign-in, in an embedded browser with a cookie store of its own.
        builder.Services.AddSingleton<IWebProfile, WebProfile>();
        builder.Services.AddSingleton<IWaypointSignIn, WaypointSignIn>();
        builder.Services.AddSingleton<IInstalledRelease, InstalledRelease>();
        builder.Services.AddSingleton<MainPage>();

        var app = builder.Build();
        app.Services.GetRequiredService<HaloDiagnostics>().Info($"Ancilla {DiagnosticsReport.AppVersion} started");
        // Exceptions that end the app, or that a background task threw unseen, go in the log too.
        app.Services.GetRequiredService<DiagnosticLog>().CatchUnhandled();
        // Looks for a new version once a day, in the background; the banner shows if there is one.
        _ = app.Services.GetRequiredService<AppUpdates>().CheckAsync();
        return app;
    }
}
