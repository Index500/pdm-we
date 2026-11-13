using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Pdm.Client;

namespace Pdm.Server.Tests;

/// <summary>
/// Echter PDM-Server im Speicher: eigene SQLite-Datei und eigener Tresor je Testklasse,
/// Anmeldung ueber den Header "X-Test-User" statt Windows-Anmeldung.
/// </summary>
public sealed class PdmTestServer(IReadOnlyDictionary<string, string>? settings = null) : WebApplicationFactory<Program>
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "pdm-test-" + Guid.NewGuid().ToString("N"));

    public string VaultPath => Path.Combine(Root, "tresor");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(Root);
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Pdm", "Data Source=" + Path.Combine(Root, "pdm.db"));
        builder.UseSetting("Pdm:Database:Provider", "Sqlite");
        builder.UseSetting("Pdm:Vault:Path", VaultPath);
        // Bisherige Tests ohne Rollenvergabe: neue Benutzer duerfen konstruieren und pruefen (E12-Tests stellen das um)
        builder.UseSetting("Pdm:Roles:NewUserRoles", "Designer, Reviewer");
        foreach (var (key, value) in settings ?? new Dictionary<string, string>()) builder.UseSetting(key, value);
        builder.ConfigureLogging(l => l.SetMinimumLevel(LogLevel.Warning));
        builder.ConfigureTestServices(services =>
        {
            services.AddAuthentication(o =>
                {
                    o.DefaultScheme = TestAuthHandler.SchemeName;
                    o.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                    o.DefaultChallengeScheme = TestAuthHandler.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
        });
    }

    /// <summary>Client als angemeldeter Benutzer (oder anonym bei <c>null</c>).</summary>
    public PdmClient ClientFor(string? user)
    {
        var http = CreateClient();
        if (user is not null) http.DefaultRequestHeaders.Add(TestAuthHandler.HeaderName, user);
        return new PdmClient(http);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing || !Directory.Exists(Root)) return;
        try
        {
            foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException) { /* SQLite-Datei evtl. noch gesperrt - Temp-Ordner wird vom System bereinigt */ }
        catch (UnauthorizedAccessException) { }
    }
}

public sealed class TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Test";
    public const string HeaderName = "X-Test-User";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(HeaderName, out var user) || string.IsNullOrWhiteSpace(user))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, user.ToString())], SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}

/// <summary>Lokaler Arbeitsbereich mit Testdateien.</summary>
public sealed class TestWorkspace : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "pdm-ws-" + Guid.NewGuid().ToString("N"));

    public string Write(string relativePath, string content)
    {
        var path = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        try { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); } catch (IOException) { }
    }
}
