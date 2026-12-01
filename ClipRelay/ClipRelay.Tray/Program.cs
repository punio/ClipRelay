using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using ClipRelay;
using ClipRelay.Tray;
using ClipRelay.Desktop.Model;
using ClipRelay.Desktop.View;
using ClipRelay.Tray.Model;
using ClipRelay.Tray.View;
using ClipRelay.Desktop.ViewModel;
using FileLogger;

// Keep the named mutex alive across RunAsync without taking thread-affine ownership.
using var singleInstance = new Mutex(false, @"Local\ClipRelay.Tray", out var isFirstInstance);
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

builder.Services.AddSingleton<CloudApiClient>();
builder.Services.AddSingleton<IClipboardStore>(services => new CloudClipboardStore(services.GetRequiredService<CloudApiClient>));
builder.Services.AddSingleton(services => new MainModel(
	services.GetRequiredService<ILogger<MainModel>>(),
	services.GetRequiredService<IClipboardStore>()));
builder.Services.AddSingleton<MainViewModel>();

var app = builder.Build();

var logger = app.Services.GetRequiredService<ILogger<App>>();
logger.LogInformation("Application start. (ver.{Version})", Assembly.GetEntryAssembly()?.GetName().Version);

if (!string.IsNullOrWhiteSpace(builder.Configuration.GetSection(CloudSettings.SectionName)[CloudSettings.BaseUrl]))
{
	try
	{
		_ = app.Services.GetRequiredService<CloudApiClient>();
	}
	catch (Exception e) when (e is InvalidOperationException or CryptographicException or UnauthorizedAccessException)
	{
		logger.LogWarning("Cloud connection setup failed. {Reason}", e.Message);
	}
}

await app.RunAsync();
