using ElectronNET.API;
using ElectronNET.API.Entities;
using FluentValidation;
using Fluxor;
using Fluxor.Blazor.Web.ReduxDevTools;
using Mediator;
using Messentra;
using Messentra.Features;
using Messentra.Features.Explorer.Resources;
using Messentra.Features.Settings.Cache;
using Messentra.Infrastructure;
using Messentra.Infrastructure.Database;
using Messentra.Infrastructure.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using MudBlazor.Services;
using Serilog;
using App = Messentra.Features.App;
// ReSharper disable AccessToModifiedClosure

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
#if DEBUG
    EnvironmentName = "Development",
#else
    EnvironmentName = "Production",
#endif
});

if (string.IsNullOrEmpty(builder.Environment.WebRootPath))
    builder.Environment.WebRootPath = Path.Combine(AppContext.BaseDirectory, "publish", "bin", "wwwroot");

LoggingConfiguration.ConfigureLogging(builder.Host);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddMcpServer()
    .WithHttpTransport(opts => opts.Stateless = true)
    .WithToolsFromAssembly();

builder.Services.AddElectron();
builder.Services.AddMudServices();
builder.Services.AddMemoryCache();
builder.Services.AddFluxor(x =>
{
    x.ScanAssemblies(typeof(Program).Assembly);

    if (builder.Environment.IsDevelopment())
        x.UseReduxDevTools();
});
builder.Services.AddMediator(opts =>
{
    opts.ServiceLifetime = ServiceLifetime.Scoped;
});
builder.Services.AddValidatorsFromAssemblyContaining<Program>();

// Database
var dbDirectory = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "Messentra");
Directory.CreateDirectory(dbDirectory);

builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dbDirectory, "keys")))
    .SetApplicationName("Messentra");

builder.Services.AddDbContextFactory<MessentraDbContext>((serviceProvider, options) =>
{
    var environment = serviceProvider.GetRequiredService<IHostEnvironment>();

    var dbName = environment.IsDevelopment() ? "Messentra_test.db" : "Messentra.db";
    var dbPath = Path.Combine(dbDirectory, dbName);

    options.UseSqlite($"Data Source={dbPath}");
});

// Services
builder.Services.AddInfrastructure();
builder.Services.AddServices();
builder.Services.AddScoped<ResourceSelector>();

WebApplication? webApplication = null;

builder.UseElectron(args, async () =>
{
    // Main window - must be created first: the Electron host remembers the options of the first window
    // and reuses them when it recreates the main window on macOS (Dock click after all windows were closed).
    var options = new BrowserWindowOptions
    {
        Title = "Messentra",
        Show = false,
        IsRunningBlazor = true,
        MinHeight = 768,
        MinWidth = 1024,
        Width = 1024,
        Height = 768,
        WebPreferences = new WebPreferences
        {
            NodeIntegration = false,
            ContextIsolation = true,
            DevTools = builder.Environment.IsDevelopment()
        }
    };

    if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        options.AutoHideMenuBar = true;

    if (!builder.Environment.IsDevelopment())
    {
        ElectronMenu.CreateApplicationMenu(async () =>
        {
            if(webApplication is null)
                return;
            
            using var scope = webApplication.Services.CreateScope();
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
            await mediator.Send(new ClearCacheCommand());
        });
    }
    
    var browserWindow = await Electron.WindowManager.CreateWindowAsync(options);

    // Subscribe right away: the Electron host caches an early ready-to-show under the most recently
    // created window, so subscribing after the splash exists could miss the main window's readiness.
    // The main window may become ready before or after the splash is created - handle both orders.
    var splashLock = new Lock();
    BrowserWindow? splash = null;
    var isMainWindowReady = false;

    browserWindow.OnReadyToShow += () =>
    {
        lock (splashLock)
        {
            isMainWindowReady = true;
            splash?.Close();
        }

        browserWindow.Show();
    };

    if (builder.Environment.IsDevelopment())
    {
        var extensionPath = builder.Configuration["ReduxDevTools:ExtensionPath"];
        if (!string.IsNullOrWhiteSpace(extensionPath))
            await browserWindow.WebContents.Session.LoadExtensionAsync(extensionPath);
    }

    // Splash screen
    var splashOptions = new BrowserWindowOptions
    {
        Width = 400,
        Height = 300,
        Frame = false,
        Movable = false,
        AlwaysOnTop = true,
        Show = true,
        IsRunningBlazor = false
    };
    var splashUrl = new Uri(Path.Combine(builder.Environment.WebRootPath, "splash.html")).AbsoluteUri;
    var createdSplash = await Electron.WindowManager.CreateWindowAsync(splashOptions, splashUrl);

    lock (splashLock)
    {
        if (isMainWindowReady)
            createdSplash.Close();
        else
            splash = createdSplash;
    }

    // macOS: the main window is recreated (hidden, Show = false) when the app is activated again
    // after all windows were closed - the startup callback does not run again, so show it here.
    Electron.WindowManager.MainWindowRecreated += recreatedWindow =>
    {
        recreatedWindow.OnReadyToShow += recreatedWindow.Show;
    };
});

var app = builder.Build();
webApplication = app;

ConnectionStringProtection.Initialize(app.Services.GetRequiredService<IDataProtectionProvider>());

using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<MessentraDbContext>();
    await dbContext.Database.MigrateAsync();
}

bool isMcpEnabled;
using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<MessentraDbContext>();
    var settings = await dbContext.Set<Messentra.Domain.UserSettings>().AsNoTracking().FirstOrDefaultAsync();
    isMcpEnabled = settings?.IsMcpEnabled ?? false;
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();
if (isMcpEnabled)
    app.MapMcp("mcp");

try
{
    app.Run();
}
finally
{
    Log.CloseAndFlush();
}