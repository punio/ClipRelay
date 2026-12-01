using System.IO;
using System.Reflection;
using ClipRelay.Drive;
using ClipRelay.Desktop.Model;
using ClipRelay.Desktop.View;
using ClipRelay.Drive.Model;
using ClipRelay.Drive.View;
using ClipRelay.Desktop.ViewModel;
using FileLogger;

// Keep the named mutex alive across RunAsync without taking thread-affine ownership.
using var singleInstance = new Mutex(false, @"Local\ClipRelay.Drive", out var isFirstInstance);
if (!isFirstInstance)
{
	return;
}

Directory.SetCurrentDirectory(AppContext.BaseDirectory);

#if DEBUG
var builder = WpfApplication<App, MainWindow>.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Development.json", optional: true, reloadOnChange: true);
#else
var builder = WpfApplication<App, TrayWindow>.CreateBuilder(args);
builder.Services.AddTransient<MainWindow>();
builder.Services.AddSingleton<Func<MainWindow>>(services => services.GetRequiredService<MainWindow>);
#endif

builder.Host.ConfigureLogging((_, logging) =>
{
	logging.ClearProviders();
	logging.AddFileLogger(options => Directory.CreateDirectory(options.OutputFolder));
});

builder.Services.AddSingleton<RcloneClipboardDownloader>();
builder.Services.AddSingleton<IClipboardStore, ClipboardFileStore>();
builder.Services.AddSingleton(services => new MainModel(
	services.GetRequiredService<ILogger<MainModel>>(),
	services.GetRequiredService<IClipboardStore>()));
builder.Services.AddSingleton<MainViewModel>();

var app = builder.Build();

var logger = app.Services.GetRequiredService<ILogger<App>>();
logger.LogInformation("Application start. (ver.{Version})", Assembly.GetEntryAssembly()?.GetName().Version);

await app.RunAsync();
