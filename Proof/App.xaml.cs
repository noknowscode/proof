using System.Diagnostics.CodeAnalysis;
using Uno.Resizetizer;

namespace Proof;

public partial class App : Application
{
    /// <summary>
    /// Initializes the singleton application object. This is the first line of authored code
    /// executed, and as such is the logical equivalent of main() or WinMain().
    /// </summary>
    public App()
    {
        this.InitializeComponent();
    }

    protected Window? MainWindow { get; private set; }
    protected IHost? Host { get; private set; }

    [SuppressMessage("Trimming", "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code", Justification = "Uno.Extensions APIs are used in a way that is safe for trimming in this template context.")]
    protected async override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var builder = this.CreateBuilder(args)
            // Add navigation support for toolkit controls such as TabBar and NavigationView
            .UseToolkitNavigation()
            .Configure(host => host
#if DEBUG
                // Switch to Development environment when running in DEBUG
                .UseEnvironment(Environments.Development)
#endif
                .UseLogging(configure: (context, logBuilder) =>
                {
                    // Configure log levels for different categories of logging
                    logBuilder
                        .SetMinimumLevel(
                            context.HostingEnvironment.IsDevelopment() ?
                                LogLevel.Information :
                                LogLevel.Warning)

                        // Default filters for core Uno Platform namespaces
                        .CoreLogLevel(LogLevel.Warning);

                    // Uno Platform namespace filter groups
                    // Uncomment individual methods to see more detailed logging
                    //// Generic Xaml events
                    //logBuilder.XamlLogLevel(LogLevel.Debug);
                    //// Layout specific messages
                    //logBuilder.XamlLayoutLogLevel(LogLevel.Debug);
                    //// Storage messages
                    //logBuilder.StorageLogLevel(LogLevel.Debug);
                    //// Binding related messages
                    //logBuilder.XamlBindingLogLevel(LogLevel.Debug);
                    //// Binder memory references tracking
                    //logBuilder.BinderMemoryReferenceLogLevel(LogLevel.Debug);
                    //// DevServer and HotReload related
                    //logBuilder.HotReloadCoreLogLevel(LogLevel.Information);
                    //// Debug JS interop
                    //logBuilder.WebAssemblyLogLevel(LogLevel.Debug);

                }, enableUnoLogging: true)
                .UseConfiguration(configure: configBuilder =>
                    configBuilder
                        .EmbeddedSource<App>()
                        .Section<AppConfig>()
                        .Section<MeasurementConfig>()
                        .Section<RecordsConfig>()
                )

                // Enable localization (see appsettings.json for supported languages)
                .UseLocalization()
                .ConfigureServices((context, services) =>
                {
                    services.AddSingleton<Proof.Services.IClock, Proof.Services.SystemClock>();
                    services.AddSingleton<Proof.Services.IWorkOrderService, Proof.Services.WorkOrderService>();
                    services.AddSingleton<Proof.Services.IToolCalibrationService, Proof.Services.ToolCalibrationService>();
                    services.AddSingleton<Proof.Services.IMotion, Proof.Services.Motion>();
                    services.AddSingleton<Proof.Services.IRecordStore, Proof.Services.RecordStore>();
                    services.AddSingleton<Proof.Services.IWorkbench, Proof.Services.WorkbenchStore>();
                })
                .UseNavigation(ReactiveViewModelMappings.ViewModelMappings, RegisterRoutes)
            );
        MainWindow = builder.Window;

#if DEBUG
        // Headless runs (CI, captures) set PROOF_NO_STUDIO=1 to skip the Studio connection.
        if (Environment.GetEnvironmentVariable("PROOF_NO_STUDIO") != "1")
        {
            MainWindow.UseStudio();
        }
#endif
        MainWindow.SetWindowIcon();

        Host = await MainWindow.InitializeNavigationAsync(
            () => Task.FromResult(builder.Build()),
            initialRoute: "Main"
        );
    }

    private static void RegisterRoutes(IViewRegistry views, IRouteRegistry routes)
    {
        // Mirrors the SPEC route tree: Main hosts a Visibility region with the three rail destinations.
        views.Register(
            new ViewMap<MainPage, MainModel>(),
            new ViewMap<InspectPage, InspectModel>(),
            new ViewMap<RecordsPage, RecordsModel>(),
            new ViewMap<ToolsPage, ToolsModel>(),
            new ResultDataViewMap<PaletteDialog, PaletteModel, Proof.Domain.PaletteCommand>(Data: new DataMap<PaletteRequest>()),
            new ViewMap<KeysDialog>()
        );

        routes.Register(
            new RouteMap("Main", View: views.FindByViewModel<MainModel>(), IsDefault: true, Nested:
            [
                new RouteMap("Inspect", View: views.FindByViewModel<InspectModel>(), IsDefault: true),
                new RouteMap("Records", View: views.FindByViewModel<RecordsModel>()),
                new RouteMap("Tools", View: views.FindByViewModel<ToolsModel>()),
            ]),
            new RouteMap("Palette", View: views.FindByViewModel<PaletteModel>()),
            new RouteMap("Keys", View: views.FindByView<KeysDialog>())
        );
    }
}
