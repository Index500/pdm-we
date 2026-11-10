using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Api;
using Pdm.Server.Data;
using Pdm.Server.Services;
using Pdm.Server.Storage;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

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
builder.Services.AddSingleton<IBlobStore>(_ => new FileSystemBlobStore(vaultPath));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<NumberService>();
builder.Services.AddScoped<CheckInService>();
builder.Services.AddScoped<LifecycleService>();
builder.Services.AddScoped<ProjectService>();
builder.Services.AddScoped<FieldService>();
builder.Services.Configure<LifecycleOptions>(config.GetSection("Pdm:Lifecycle"));

// ---- Anmeldung: Windows-Anmeldung (Kerberos/NTLM). Kein eigenes Passwortmanagement.
// Negotiate laeuft nur auf Kestrel; die automatisierten Tests (Umgebung "Testing") registrieren ihr eigenes Schema.
if (builder.Environment.IsEnvironment("Testing")) builder.Services.AddAuthentication();
else builder.Services.AddAuthentication(NegotiateDefaults.AuthenticationScheme).AddNegotiate();
builder.Services.AddAuthorization(o => o.FallbackPolicy = o.DefaultPolicy);

builder.Services.ConfigureHttpJsonOptions(o => PdmJson.Apply(o.SerializerOptions));
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 64L * 1024 * 1024);

var app = builder.Build();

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
}

app.MapGet("/health", () => Results.Ok(new { status = "ok", version = typeof(Program).Assembly.GetName().Version?.ToString() }))
   .AllowAnonymous();
app.MapPdmApi();

app.Run();

/// <summary>Fuer WebApplicationFactory in den Tests.</summary>
public partial class Program;
