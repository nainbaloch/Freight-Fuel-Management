using System.Windows;
using System.Windows.Threading;
using BGLFreightFuel.Models;
using BGLFreightFuel.Services.Calculation;
using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.ErrorLog;
using BGLFreightFuel.Services.Import;
using BGLFreightFuel.Services.Navigation;
using BGLFreightFuel.Services.FreightImpact;
using BGLFreightFuel.Services.Printing;
using BGLFreightFuel.Services.Pso;
using BGLFreightFuel.ViewModels;
using BGLFreightFuel.Views;
using BGLFreightFuel.Views.Pages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Windows.Controls;

namespace BGLFreightFuel;

public partial class App : Application
{
    private IHost? _host;
    private bool _mainWindowShown;
    private static Mutex? _singleInstanceMutex;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Single-instance guard: do copies ek sath chalein to PSO sync/log/data sab double hota hai.
        _singleInstanceMutex = new Mutex(true, "BGLFreightFuel_SingleInstance", out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show(
                "BGL Freight & Fuel Monitoring System pehle se khuli hai (taskbar/check kar lein).\n\n" +
                "Do copies ek sath chalana data double-sync kar sakta hai — is liye ye copy band kar di gayi.",
                "BGL Freight & Fuel Monitoring System",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        _host = Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration((_, config) =>
            {
                config.SetBasePath(AppContext.BaseDirectory);
                config.AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);
            })
            .ConfigureServices((context, services) =>
            {
                services.Configure<AppSettings>(context.Configuration);
                services.AddSingleton<IErrorLogService, ErrorLogService>();
                services.AddSingleton<IDatabaseService>(_ => new DatabaseService(DatabaseService.DefaultPath));
                services.AddSingleton<IFreightCalculator, FreightCalculator>();
                services.AddSingleton<IWorkbookImporter, WorkbookImporter>();
                services.AddSingleton<IDashboardReader, DashboardReader>();
                services.AddSingleton<IDailyImpactReader, DailyImpactReader>();
                services.AddSingleton<IFreightAuditReader, FreightAuditReader>();
                services.AddSingleton<ICalculatorEntryWriter, CalculatorEntryWriter>();
                services.AddSingleton<IDailyImpactPrintService, DailyImpactPrintService>();
                services.AddSingleton<IPsoScraper, PsoScraper>();
                services.AddSingleton<IPsoRateWriter, PsoRateWriter>();
                // SYNC NOW (Dashboard) usi singleton instance ko trigger karta hai — hosted service isi par chalta hai.
                services.AddSingleton<PsoSyncService>();
                services.AddHostedService(sp => sp.GetRequiredService<PsoSyncService>());
                services.AddSingleton<INavigationService, NavigationService>();
                services.AddSingleton<ICalculatorDraftHolder, CalculatorDraftHolder>();
                services.AddSingleton<DashboardViewModel>();
                services.AddSingleton<DashboardPage>();
                services.AddSingleton<DailyImpactViewModel>();
                services.AddSingleton<DailyImpactPage>();
                services.AddSingleton<DateWiseImpactViewModel>();
                services.AddSingleton<DateWiseImpactPage>();
                services.AddSingleton<IFreightImpactService, FreightImpactService>();
                services.AddSingleton<IFreightImpactPrintService, FreightImpactPrintService>();
                services.AddSingleton<FreightImpactPrintService>();
                services.AddSingleton<FreightImpactViewModel>();
                services.AddSingleton<FreightImpactPage>();
                services.AddSingleton<RevisionReviewViewModel>();
                services.AddSingleton<RevisionReviewPage>();
                services.AddSingleton<DailyImpactExcelViewModel>();
                services.AddSingleton<DailyImpactSheetPage>();
                services.AddSingleton<FreightHistoryViewModel>();
                services.AddSingleton<FreightHistoryPage>();
                services.AddSingleton<HsdHistoryViewModel>();
                services.AddSingleton<HsdHistoryPage>();
                services.AddSingleton<CalculatorViewModel>();
                services.AddSingleton<CalculatorPage>();
                services.AddSingleton<Func<string, UserControl>>(sp => name => name switch
                {
                    "Dashboard" => sp.GetRequiredService<DashboardPage>(),
                    "Calculator" => sp.GetRequiredService<CalculatorPage>(),
                    "Freight Rates" => sp.GetRequiredService<FreightHistoryPage>(),
                    "Fuel / Diesel" => sp.GetRequiredService<HsdHistoryPage>(),
                    "Freight Recommendation" => sp.GetRequiredService<RevisionReviewPage>(),
                    "Daily Impact" => sp.GetRequiredService<DailyImpactSheetPage>(),
                    "Freight Impact" => sp.GetRequiredService<FreightImpactPage>(),
                    "Reports" => sp.GetRequiredService<DailyImpactPage>(), // approved report template (4-part docs) — Reports ke under
                    _ => new PlaceholderPage(name),
                });
                services.AddSingleton<MainWindowViewModel>();
                services.AddSingleton<MainWindow>();
            })
            .Build();

        HookGlobalExceptionHandlers();

        // Migrations hosted services (PSO auto-sync) se PEHLE — warna sync ko tables nahi milenge.
        // Security FIX: host sirf AIK dafa, migrations ke BAAD start hota hai (pehle double-start tha).
        ApplyDatabaseMigrationsSafely();

        await _host.StartAsync();

        _host.Services.GetRequiredService<MainWindow>().Show();
        _mainWindowShown = true;
    }

    /// <summary>
    /// Migration failure app ko crash nahi karegi — error_log.txt me jayegi aur
    /// shell phir bhi khulega (Step 2b+ features DB ke baghair degrade honge).
    /// </summary>
    private void ApplyDatabaseMigrationsSafely()
    {
        var errorLog = _host?.Services.GetService<IErrorLogService>();
        try
        {
            _host?.Services.GetRequiredService<IDatabaseService>().Initialize();
        }
        catch (Exception ex)
        {
            errorLog?.Critical("Database initialization", ex);
            MessageBox.Show(
                "Local database could not be prepared. Details were written to error_log.txt.",
                "BGL Freight & Fuel Monitoring System",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_host is not null)
        {
            await _host.StopAsync(TimeSpan.FromSeconds(5));
            _host.Dispose();
        }

        base.OnExit(e);
    }

    private void HookGlobalExceptionHandlers()
    {
        var errorLog = _host?.Services.GetService<IErrorLogService>();

        DispatcherUnhandledException += (_, args) =>
        {
            errorLog?.Critical("UI thread", args.Exception);
            MessageBox.Show(
                "An unexpected error occurred. Details were written to error_log.txt.",
                "BGL Freight & Fuel Monitoring System",
                MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;

            if (!_mainWindowShown)
            {
                // Startup ke dauran crash → zombie headless process na reh jaye.
                Shutdown(-1);
            }
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                errorLog?.Critical("AppDomain", ex);
            }
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            errorLog?.Critical("Unobserved task", args.Exception);
            args.SetObserved();
        };
    }
}
