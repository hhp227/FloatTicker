using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using StockFloat.App.Localization;
using StockFloat.App.Services;
using StockFloat.App.ViewModels;
using StockFloat.App.Views;
using StockFloat.Data.Logging;
using StockFloat.Data.Persistence;
using StockFloat.Data.Providers.Finnhub;
using StockFloat.Data.Providers.Kis;
using StockFloat.Data.Providers.Toss;
using StockFloat.Data.Providers.Yahoo;
using StockFloat.Data.Providers;
using StockFloat.Data.Providers.Mock;
using StockFloat.Data.Services;
using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Services;

namespace StockFloat.App;

/// <summary>Composition root (tasks T028): DI, logging, single instance, global exception handling, graceful shutdown.</summary>
#pragma warning disable CA1001 // handles are released in ExitAsync, the only shutdown path
public partial class App : Application
#pragma warning restore CA1001
{
    private const string InstanceName = "Local\\StockFloat.SingleInstance.6f1c2b";
    private const string ActivateEventName = "Local\\StockFloat.Activate.6f1c2b";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _activateEvent;
    private ServiceProvider? _services;
    private Microsoft.Extensions.Logging.ILogger? _logger;
    private bool _exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // A small text-only widget: software rendering avoids ~210 MB of GPU-driver memory and was also cheaper on CPU
        // in measurements (research R13, constitution III).
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        _instanceMutex = new Mutex(initiallyOwned: true, InstanceName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            // Second launch: ask the running instance to show itself, then quit (ui-contract).
            try
            {
                using var signal = EventWaitHandle.OpenExisting(ActivateEventName);
                signal.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
            }

            _instanceMutex.Dispose();
            _instanceMutex = null;
            Shutdown(0);
            return;
        }

        Log.Logger = LoggingSetup.Create();
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        _ = StartAsync(CommandLineOptions.Parse(e.Args));
    }

    private async Task StartAsync(CommandLineOptions options)
    {
        try
        {
            var store = new JsonSettingsStore();
            var load = await store.LoadAsync(CancellationToken.None).ConfigureAwait(true);
            var settings = options.ResetSettings
                ? new SettingsLoadResult(await store.ResetAsync(CancellationToken.None).ConfigureAwait(true), WasReset: false)
                : load;

            Localizer.Current.Apply(settings.Settings.Language, this);
            ThemeManager.Apply(settings.Settings.Theme, this);
            _services = ConfigureServices(store, settings, options);
            foreach (var registration in _services.GetRequiredService<ProviderRegistry>().Registrations)
            {
                SecretRedactor.RegisterSecret(_services.GetRequiredService<ISecretStore>().GetApiKey(registration.Id));
            }

            _logger = _services.GetRequiredService<ILogger<App>>();
            var requested = options.Provider ?? settings.Settings.ProviderId;
            _logger.LogInformation("StockFloat starting (provider={Provider}, resolved={Resolved}, scenario={Scenario})",
                requested, _services.GetRequiredService<ProviderRegistry>().ResolveId(requested), options.MockScenario ?? "none");

            var windows = (WindowService)_services.GetRequiredService<IWindowService>();
            windows.ExitHandler = ExitAsync;

            var main = _services.GetRequiredService<MainWindow>();
            var vm = _services.GetRequiredService<MainViewModel>();
            var tray = _services.GetRequiredService<TrayIconService>();
            tray.IsMainVisible = () => main.IsVisible;
            _services.GetRequiredService<ConnectivityMonitor>();
            _services.GetRequiredService<CostAlertService>();
            main.Show();

            var market = _services.GetRequiredService<MarketDataService>();
            await market.SetInstrumentsAsync(vm.CurrentInstruments, CancellationToken.None).ConfigureAwait(true);
            await market.StartAsync(options.Provider ?? settings.Settings.ProviderId, CancellationToken.None).ConfigureAwait(true);

            ListenForActivation(windows);
        }
#pragma warning disable CA1031 // last-resort: report and exit cleanly
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Log.Fatal(ex, "Startup failed");
            MessageBox.Show(Localizer.Current.Get("App.StartFailed") + "\n" + ex.Message, "StockFloat", MessageBoxButton.OK, MessageBoxImage.Error);
            await ExitAsync().ConfigureAwait(true);
        }
    }

    private ServiceProvider ConfigureServices(JsonSettingsStore store, SettingsLoadResult settings, CommandLineOptions options)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddSerilog(Log.Logger, dispose: false));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(sp => new MarketSessionCalculator(sp.GetRequiredService<TimeProvider>(), settings.Settings.MarketTimeZoneId));
        services.AddSingleton<ISettingsStore>(store);
        services.AddSingleton(sp => new SettingsService(store, settings.Settings, settings.WasReset));
        services.AddSingleton<ISecretStore>(_ => new DpapiSecretStore());
        services.AddSingleton(_ => new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            Timeout = TimeSpan.FromSeconds(15),
        });
        services.AddSingleton(sp =>
        {
            // Provider swap point: one Register call per vendor (README "Adding a data provider").
            var registry = new ProviderRegistry(sp.GetRequiredService<ISecretStore>());
            var time = sp.GetRequiredService<TimeProvider>();
            var yahoo = new YahooIndexSource(sp.GetRequiredService<HttpClient>(), time,
                logger: sp.GetRequiredService<ILoggerFactory>().CreateLogger<YahooIndexSource>());
            registry.OverlayEnabled = settings.Settings.YahooIndicesEnabled;
            registry.Overlay = provider => YahooIndexOverlayProvider.ShouldWrap(provider)
                ? new YahooIndexOverlayProvider(provider, yahoo, time,
                    logger: sp.GetRequiredService<ILoggerFactory>().CreateLogger<YahooIndexOverlayProvider>())
                : provider;
            var scenario = MockScenario.Parse(options.MockScenario);
            registry.Register(new ProviderRegistration(ProviderRegistry.MockId, "Demo data", RequiresApiKey: false,
                _ => new MockMarketDataProvider(new MockProviderOptions { Scenario = scenario }, time)));
            registry.Register(new ProviderRegistration(FinnhubMarketDataProvider.ProviderId, "Finnhub", RequiresApiKey: true,
                key => new FinnhubMarketDataProvider(key!, sp.GetRequiredService<HttpClient>(), time,
                    loggerFactory: sp.GetRequiredService<ILoggerFactory>())));
            registry.Register(new ProviderRegistration(KisMarketDataProvider.ProviderId, "한국투자증권 KIS (APPKEY:APPSECRET)", RequiresApiKey: true,
                key => new KisMarketDataProvider(key!, sp.GetRequiredService<HttpClient>(), time,
                    tokenCache: new DpapiKisTokenCache(),
                    loggerFactory: sp.GetRequiredService<ILoggerFactory>())));
            registry.Register(new ProviderRegistration(TossMarketDataProvider.ProviderId, "토스증권 (CLIENTID:CLIENTSECRET)", RequiresApiKey: true,
                key => new TossMarketDataProvider(key!, sp.GetRequiredService<HttpClient>(), time,
                    loggerFactory: sp.GetRequiredService<ILoggerFactory>())));
            return registry;
        });
        services.AddSingleton(sp => new MarketDataService(
            sp.GetRequiredService<ProviderRegistry>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<MarketSessionCalculator>(),
            logger: sp.GetRequiredService<ILogger<MarketDataService>>()));
        services.AddSingleton<IUiDispatcher>(_ => new UiDispatcher(Dispatcher));
        services.AddSingleton<IWindowService, WindowService>();
        services.AddSingleton<WindowPlacementService>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();
        services.AddSingleton<TrayIconService>();
        services.AddSingleton<ConnectivityMonitor>();
        services.AddSingleton<CostAlertService>();
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<SettingsWindow>();
        services.AddTransient<WatchlistManagerViewModel>();
        services.AddTransient<WatchlistManagerWindow>();
        return services.BuildServiceProvider();
    }

    private void ListenForActivation(IWindowService windows)
    {
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        var signal = _activateEvent;
        var thread = new Thread(() =>
        {
            try
            {
                while (signal.WaitOne())
                {
                    if (_exiting)
                    {
                        return;
                    }

                    Dispatcher.BeginInvoke(windows.ShowMain);
                }
            }
            catch (ObjectDisposedException)
            {
            }
        })
        { IsBackground = true, Name = "StockFloat activation listener" };
        thread.Start();
    }

    /// <summary>Graceful shutdown: save settings, stop network work, remove the tray icon, flush logs (constitution IV).</summary>
    private async Task ExitAsync()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        try
        {
            if (_services is not null)
            {
                var main = _services.GetRequiredService<MainWindow>();
                _services.GetRequiredService<WindowPlacementService>().Save(main);
                await _services.GetRequiredService<SettingsService>().FlushAsync().ConfigureAwait(true);
                await _services.GetRequiredService<MarketDataService>().StopAsync().ConfigureAwait(true);
                main.IsShuttingDown = true;
                await _services.DisposeAsync().ConfigureAwait(true);
            }
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Log.Error(ex, "Error during shutdown");
        }
        finally
        {
            _activateEvent?.Set();
            _activateEvent?.Dispose();
            _instanceMutex?.ReleaseMutex();
            _instanceMutex?.Dispose();
            await Log.CloseAndFlushAsync().ConfigureAwait(true);
            Shutdown(0);
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Unhandled UI exception");
        e.Handled = true; // keep running (FR-022)
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Unobserved task exception");
        e.SetObserved();
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e) =>
        Log.Fatal(e.ExceptionObject as Exception, "Unhandled exception (terminating={Terminating})", e.IsTerminating);
}
