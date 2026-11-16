using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Api;
using Microsoft.Extensions.Hosting.WindowsServices;
using Pdm.Server.Data;
using Pdm.Server.Hosting;
using Pdm.Server.Services;
using Pdm.Server.Storage;

// Wartungsbefehle (backup, restore, verify, version) laufen ohne Webserver, siehe ServerCli.
var (command, commandArgs, hostArgs) = ServerCli.Split(args);

// Als Programm gestartet (Dienst, Befehl, Konsole) ist das aktuelle Verzeichnis beliebig (z. B. System32):
// Einstellungen immer neben der exe lesen. In den Tests (WebApplicationFactory) bestimmt die Testumgebung den Ordner.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = hostArgs,
    ContentRootPath = System.Reflection.Assembly.GetEntryAssembly() == typeof(Program).Assembly ? AppContext.BaseDirectory : null,
});
var config = builder.Configuration;

// ---- Installation (Erweiterungsplan §9): Einstellungen aus ProgramData, Windows-Dienst, Protokolldatei
builder.Host.UseWindowsService(o => o.ServiceName = PdmPaths.ServiceName);
if (builder.Environment.IsProduction())
{
    // Nach appsettings.json, aber VOR Umgebungsvariablen und Kommandozeile: Diese duerfen server.json uebersteuern.
    var sources = ((IConfigurationBuilder)config).Sources;
    var afterAppSettings = sources.Select((s, i) => (s, i))
        .LastOrDefault(x => x.s is Microsoft.Extensions.Configuration.Json.JsonConfigurationSource j && j.Path?.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase) == true).i + 1;
    var serverJson = new Microsoft.Extensions.Configuration.Json.JsonConfigurationSource { Path = PdmPaths.ServerConfigFile, Optional = true, ReloadOnChange = false };
    serverJson.ResolveFileProvider();
    sources.Insert(afterAppSettings, serverJson);
}
if (config["Pdm:Server:Urls"] is { Length: > 0 } urls && command is null)
{
    builder.WebHost.UseUrls(urls.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}
if (config["Pdm:Logging:Directory"] is { Length: > 0 } logDirectory)
{
    builder.Logging.AddProvider(new FileLoggerProvider(Environment.ExpandEnvironmentVariables(logDirectory), command is null ? "server" : command));
}

// ---- Datenbank: PostgreSQL (Betrieb) oder SQLite (lokale Entwicklung/Tests ohne Datenbankserver)
var provider = config["Pdm:Database:Provider"] ?? "Postgres";
var connectionString = Environment.ExpandEnvironmentVariables(config.GetConnectionString("Pdm")
                       ?? throw new InvalidOperationException("ConnectionStrings:Pdm fehlt (siehe docs/Entwicklungsumgebung.md)."));
var useSqlite = provider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase);
if (useSqlite)
{
    var dataSource = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connectionString).DataSource;
    var dir = Path.GetDirectoryName(Path.GetFullPath(dataSource));
    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
}
builder.Services.AddDbContext<PdmDbContext>(o =>
{
    if (useSqlite) o.UseSqlite(connectionString);
    else o.UseNpgsql(connectionString);
});

// ---- Tresor
var vaultPath = Environment.ExpandEnvironmentVariables(config["Pdm:Vault:Path"] ?? throw new InvalidOperationException("Pdm:Vault:Path fehlt."));
builder.Services.AddSingleton(_ => new FileSystemBlobStore(vaultPath));
builder.Services.AddSingleton<IBlobStore>(sp => sp.GetRequiredService<FileSystemBlobStore>());

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<NumberService>();
builder.Services.AddScoped<CheckInService>();
builder.Services.AddScoped<LifecycleService>();
builder.Services.AddScoped<TrashService>();
builder.Services.AddScoped<RenameService>();
builder.Services.AddScoped<CopyService>();
builder.Services.AddScoped<SearchService>();
builder.Services.AddScoped<PackageService>();
builder.Services.AddScoped<ProjectAccess>();
builder.Services.AddScoped<ExportService>();
builder.Services.AddScoped<ProjectService>();
builder.Services.AddScoped<FieldService>();
builder.Services.AddScoped<BackupService>();
builder.Services.AddSingleton<WorkerRegistry>();
builder.Services.AddScoped<DerivativeService>();
builder.Services.AddScoped<ArticleService>();
builder.Services.AddScoped<StructureService>();
builder.Services.AddScoped<RelationService>();
builder.Services.AddScoped<IssueService>();
builder.Services.AddScoped<UserService>();
builder.Services.AddScoped<TaskService>();
builder.Services.AddScoped<ClassService>();
builder.Services.AddScoped<ViewService>();
// ERP-Anbindung: typisierter HttpClient mit API-Schluessel (siehe Services/Erp).
builder.Services.Configure<Pdm.Server.Services.Erp.ErpOptions>(config.GetSection("Pdm:Erp"));
builder.Services.AddHttpClient<Pdm.Server.Services.Erp.ErpClient>((sp, http) =>
{
    var erp = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Pdm.Server.Services.Erp.ErpOptions>>().Value;
    var basis = erp.BaseUrl.EndsWith('/') ? erp.BaseUrl : erp.BaseUrl + "/";
    http.BaseAddress = new Uri(basis);
    http.Timeout = erp.Timeout;
});
builder.Services.AddScoped<Pdm.Server.Services.Erp.ErpExportService>();
builder.Services.AddScoped<Pdm.Server.Services.Erp.ErpOutbox>();
// Sendet den Ausgangskorb im Hintergrund; beendet sich selbst, wenn die Anbindung aus ist.
builder.Services.AddHostedService<Pdm.Server.Services.Erp.ErpOutboxSender>();
builder.Services.Configure<RoleOptions>(config.GetSection("Pdm:Roles"));
builder.Services.Configure<DerivativeOptions>(config.GetSection("Pdm:Derivatives"));
builder.Services.Configure<LifecycleOptions>(config.GetSection("Pdm:Lifecycle"));

// ---- Anmeldung: Windows-Anmeldung (Kerberos/NTLM). Kein eigenes Passwortmanagement.
// Negotiate laeuft nur auf Kestrel; die automatisierten Tests (Umgebung "Testing") registrieren ihr eigenes Schema.
if (builder.Environment.IsEnvironment("Testing")) builder.Services.AddAuthentication();
else builder.Services.AddAuthentication(NegotiateDefaults.AuthenticationScheme).AddNegotiate();
builder.Services.AddAuthorization(o => o.FallbackPolicy = o.DefaultPolicy);

builder.Services.ConfigureHttpJsonOptions(o => PdmJson.Apply(o.SerializerOptions));
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 64L * 1024 * 1024);

var app = builder.Build();

if (command is not null)
{
    // Vor dem Anlegen/Migrieren der Datenbank: "restore" braucht eine leere Datenbank.
    return await ServerCli.RunAsync(command, commandArgs, app.Services);
}

// ---- Fachliche Fehler einheitlich als PdmProblem zurueckgeben
app.Use(async (ctx, next) =>
{
    try
    {
        await next(ctx);
    }
    catch (PdmException ex) when (!ctx.Response.HasStarted)
    {
        ctx.Response.StatusCode = ex.StatusCode;
        await ctx.Response.WriteAsJsonAsync(ex.ToProblem(), PdmJson.Options);
    }
    catch (BadHttpRequestException ex) when (!ctx.Response.HasStarted)
    {
        ctx.Response.StatusCode = ex.StatusCode;
        await ctx.Response.WriteAsJsonAsync(new PdmProblem(PdmProblemCodes.InvalidRequest, ex.Message), PdmJson.Options);
    }
});

app.UseAuthentication();
app.UseAuthorization();

// ---- Datenbank anlegen/aktualisieren
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<PdmDbContext>();
    if (db.Database.IsSqlite()) await db.Database.EnsureCreatedAsync();
    else if (config.GetValue("Pdm:Database:MigrateOnStartup", false)) await db.Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<ArticleService>().BackfillAsync(CancellationToken.None);   // Bestand vor E8
    await scope.ServiceProvider.GetRequiredService<IssueService>().BackfillReleaseDatesAsync(CancellationToken.None);   // Bestand vor E5
    await scope.ServiceProvider.GetRequiredService<ClassService>().EnsureDefaultsAsync(CancellationToken.None);        // E11: Blechteil
    await scope.ServiceProvider.GetRequiredService<ViewService>().EnsureDefaultsAsync(CancellationToken.None);         // E11: Offene Freigaben
}

var serverVersion = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "?";
app.MapGet("/health", () => Results.Ok(new { status = "ok", version = serverVersion })).AllowAnonymous();

// Ohne Anmeldung: Setup (Verbindungstest) und Versionspruefung der Arbeitsplaetze
app.MapGet("/api/info", (PdmDbContext db) => new ServerInfo(PdmPaths.ProductName, serverVersion, PdmApiInfo.ApiLevel, Environment.MachineName,
        db.Database.IsSqlite() ? "SQLite" : "PostgreSQL"))
   .AllowAnonymous();
app.MapPdmApi();

app.Logger.LogInformation("{Product} Server {Version} startet (Dienst: {Service})", PdmPaths.ProductName, serverVersion, WindowsServiceHelpers.IsWindowsService());
await app.RunAsync();
return 0;

/// <summary>Fuer WebApplicationFactory in den Tests.</summary>
public partial class Program;
