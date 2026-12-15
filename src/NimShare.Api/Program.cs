using Microsoft.AspNetCore.Authentication;
using System.Globalization;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Identity.Web;
using Microsoft.Identity.Web.UI;
using NimShare.Api;
using NimShare.Api.Middleware;
using NimShare.Api.Services;
using NimShare.Core.Data;
using NimShare.Core.Entities;

var builder = WebApplication.CreateBuilder(args);

// ── Configuration ───────────────────────────────────────────────────────────
builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection(StorageOptions.SectionName));
builder.Services.Configure<IpHashOptions>(builder.Configuration.GetSection(IpHashOptions.SectionName));
builder.Services.Configure<SmtpOptions>(builder.Configuration.GetSection(SmtpOptions.SectionName));

// ── Database ───────────────────────────────────────────────────────────────
// v1.11.48 — Marcus: Azure SQL komplett raus. NimShare läuft ausschließlich
// gegen SQLite — eine einzige, immer gültige Quelle der Wahrheit, die vom
// Backup/Restore vollständig mitgesichert wird. Der frühere Runtime-Provider-
// Switch (Settings → Datenbank) hatte zwei echte Probleme: (1) eine
// erreichbare, aber nie im Menü verlinkte Seite, deren SqlServer-Migrations-
// Satz seit V189 nicht mehr nachgezogen wurde — ein Wechsel hätte auf ein
// unvollständiges Schema migriert; (2) genau dieser Mechanismus hat Marcus
// einmal ausgesperrt (Wizard schaltete auf eine leere Azure-SQL-DB trotz
// fehlgeschlagenem Daten-Copy). Kein Grund mehr, dieses Risiko am Leben zu
// halten, wenn Azure SQL ohnehin nie produktiv genutzt wird.
var connString = builder.Configuration.GetConnectionString("Default")
                 ?? "Data Source=nimshare.db";

// When Sqlite points at a mounted volume like /data/nimshare.db, make sure
// the directory exists — Azure Files creates the share, but not sub-paths.
{
    var dataSourceStart = connString.IndexOf("Data Source=", StringComparison.OrdinalIgnoreCase);
    if (dataSourceStart >= 0)
    {
        var raw = connString[(dataSourceStart + "Data Source=".Length)..];
        var end = raw.IndexOf(';');
        var path = end >= 0 ? raw[..end] : raw;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            try { Directory.CreateDirectory(dir); } catch { /* Azure Files may EPERM briefly */ }
        }
    }
}
builder.Services.AddDbContext<NimShareDbContext>(o =>
{
    // Sqlite on Azure Files (SMB mount) sees transient "unable to open
    // database file" errors when the mount is remounted or throttled. Two
    // guards: (1) enable WAL + a 15 s busy_timeout so brief locks don't
    // fault, (2) SqliteRecoveryMiddleware clears the pool + retries GETs.
    //
    // MigrationsAssembly is NimShare.Core because the migration .cs
    // files physically live under src/NimShare.Core/Migrations/ and get
    // compiled into NimShare.Core.dll (the SDK-style project auto-
    // includes any .cs under the project folder). The old
    // MigrationsAssembly("NimShare.Api") was WRONG — EF loaded Api.dll,
    // found zero Migration subclasses, MigrateAsync did nothing, and
    // every schema-change migration since V177 silently never ran. That
    // pattern was the source of the recurring "no such column" 500s;
    // the RepairSqliteMissingColumnsAsync helper below is a belt-and-
    // braces catch-up for deployed DBs that missed columns during that
    // window.
    o.UseSqlite(connString, b =>
    {
        b.MigrationsAssembly("NimShare.Core");
        b.CommandTimeout(45);
    });
});

// ── Auth ───────────────────────────────────────────────────────────────────
// Cookie sign-in is ALWAYS the default (local email+password accounts + the
// first-run admin setup wizard depend on it). Entra ID is layered on top as
// an OPTIONAL second sign-in method when AzureAd:ClientId is configured.
var entraClientId = builder.Configuration["AzureAd:ClientId"];
var entraConfigured = !string.IsNullOrWhiteSpace(entraClientId);

var authBuilder = builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/login";
        options.LogoutPath = "/logout";
        options.AccessDeniedPath = "/login";
        options.ExpireTimeSpan = TimeSpan.FromDays(30);
        options.SlidingExpiration = true;
        options.Cookie.Name = "nimshare.auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        // v1.11.21 — Marcus's Report: "manchmal, wenn ich mich einlogge,
        // besonders mobil, komm ich nicht aufs dashboard, sondern lande
        // irgendwie auf /browse, sieht komisch aus". Root cause: /browse
        // (BrowseController) rendert seine Ordner-/Datei-Liste NICHT
        // server-seitig fertig, sondern lädt sie per fetch() gegen
        // /api/v1/browse/list nach — und dieser Endpoint hängt (wie ALLE
        // api/v1/*-Routen) an der "ApiUser"-Policy, die u.a. das Cookie-
        // Schema akzeptiert. Ohne diese Events-Overrides behandelt das
        // Cookie-Middleware JEDEN nicht-authentifizierten Aufruf gleich —
        // auch einen fetch() — und schickt ein 302 auf /login?ReturnUrl=…
        // zurück. Der Browser folgt dem Redirect automatisch, fetch() bekommt
        // dann HTML statt JSON zurück, JSON.parse() wirft, die Ordnerliste
        // bleibt leer/kaputt hängen — genau das "sieht komisch aus". Auf
        // Mobile Safari läuft das Auth-Cookie durch aggressiveres
        // Hintergrund-/Tab-Handling öfter in genau dieses Zeitfenster
        // (Cookie kurz vor Ablauf beim App-Wechsel), daher "besonders mobil".
        // Der zweite Teil des Reports (Login landet auf /browse statt
        // /dashboard) ist SEPARAT und schlicht das normale ReturnUrl-
        // Verhalten (AccountController.Login redirected nach dem Login
        // dorthin, wo man ursprünglich hinwollte) — kein Bug, aber die kaputte
        // AJAX-Antwort auf DIESER Seite machte es sichtbar/verwirrend.
        options.Events.OnRedirectToLogin = ctx =>
        {
            var isApiOrAjax = ctx.Request.Path.StartsWithSegments("/api")
                || string.Equals(ctx.Request.Headers["X-Requested-With"], "XMLHttpRequest", StringComparison.OrdinalIgnoreCase)
                || (ctx.Request.Headers.Accept.ToString().Contains("application/json")
                    && !ctx.Request.Headers.Accept.ToString().Contains("text/html"));
            if (isApiOrAjax)
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            }
            ctx.Response.Redirect(ctx.RedirectUri);
            return Task.CompletedTask;
        };
        // v1.12.25: API-Aufrufe ohne Berechtigung bekommen 403 statt eines
        // 302 auf /login (Clients konnten "verboten" nicht von "abgemeldet"
        // unterscheiden).
        options.Events.OnRedirectToAccessDenied = ctx =>
        {
            if (ctx.Request.Path.StartsWithSegments("/api"))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            }
            ctx.Response.Redirect(ctx.RedirectUri);
            return Task.CompletedTask;
        };
        // v1.12.25 (SECURITY): Sitzung bei Deaktivierung, Rollen- oder
        // Passwortwechsel beenden (siehe SessionValidator).
        options.Events.OnValidatePrincipal = async ctx =>
        {
            if (ctx.Principal is null) return;
            var validator = ctx.HttpContext.RequestServices.GetRequiredService<ISessionValidator>();
            if (!await validator.IsValidAsync(ctx.Principal, ctx.HttpContext.RequestAborted))
            {
                ctx.RejectPrincipal();
                await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }
        };
    });

if (entraConfigured)
{
    // Add Entra as a SECONDARY scheme; Cookies stays the default so the local
    // login page and setup wizard work without an Entra tenant.
    authBuilder
        .AddMicrosoftIdentityWebApp(builder.Configuration.GetSection("AzureAd"),
            openIdConnectScheme: OpenIdConnectDefaults.AuthenticationScheme,
            cookieScheme: null,
            subscribeToOpenIdConnectMiddlewareDiagnosticsEvents: false)
        .EnableTokenAcquisitionToCallDownstreamApi()
        .AddInMemoryTokenCaches();

    builder.Services.AddAuthentication()
        .AddMicrosoftIdentityWebApi(builder.Configuration.GetSection("AzureAd"), jwtBearerScheme: "Bearer");
}

// Local JWT scheme for mobile clients that authenticate with email + password.
// Coexists with the Entra Bearer scheme (when Entra is configured) — the ApiUser
// policy accepts either.
builder.Services.AddSingleton<IJwtTokenService, JwtTokenService>();
builder.Services.AddSingleton<ISessionValidator, SessionValidator>();
builder.Services.AddSingleton<ILoginThrottle, LoginThrottle>();
// v1.12.25 (Z3): ImageMagick-Grenzen prozessweit beim Start setzen.
MagickLimits.Apply();
// v1.12.25 (SECURITY, S10): ohne App:PublicBaseUrl bauen Passwort-Reset- und
// Einladungs-Mails ihre Links aus dem Host-Header der Anfrage — ein Angreifer
// kann so Reset-Links auf seine Domain umbiegen.
if (!builder.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(builder.Configuration[PublicUrlExtensions.ConfigKey]))
    Console.WriteLine("[STARTUP][WARN] App:PublicBaseUrl ist nicht gesetzt — Links in E-Mails folgen dem Host-Header. Bitte App__PublicBaseUrl setzen.");
{
    // v1.12.25: Validierungsparameter über das Options-System aus dem
    // registrierten Singleton holen. Vorher baute ein zweiter
    // BuildServiceProvider() eine Kopie ALLER Singletons (ASP0000).
    builder.Services.AddOptions<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions>(JwtTokenService.SchemeName)
        .Configure<IJwtTokenService>((o, jwt) => o.TokenValidationParameters = jwt.ValidationParameters);
    builder.Services.AddAuthentication()
        .AddJwtBearer(JwtTokenService.SchemeName, o =>
        {
            o.SaveToken = true;
            // v1.12.25 (SECURITY): deaktivierte Benutzer / geänderte Passwörter
            // und Rollen machen bestehende App-Tokens ungültig.
            o.Events = new Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerEvents
            {
                OnTokenValidated = async ctx =>
                {
                    if (ctx.Principal is null) return;
                    var validator = ctx.HttpContext.RequestServices.GetRequiredService<ISessionValidator>();
                    if (!await validator.IsValidAsync(ctx.Principal, ctx.HttpContext.RequestAborted))
                        ctx.Fail("Session revoked.");
                },
            };
        })
        .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, ApiTokenAuthHandler>(
            ApiTokenAuthHandler.SchemeName, _ => { });
}

builder.Services.AddAuthorization(options =>
{
    // ApiUser accepts BOTH schemes so the same /api/v1/* endpoints work for
    //   • mobile / server-to-server clients using a JWT bearer token, AND
    //   • same-origin browser calls from the Razor UI (cookie session).
    // Cookie-authenticated state-changing calls need antiforgery. NOTE (v1.11.81): there is NO
    // global [AutoValidateAntiforgeryToken] filter — protection relies on an explicit
    // [ValidateAntiForgeryToken] on every form-post action plus the auth cookie's SameSite=Lax.
    // Body-less api/v1 POSTs that carry no antiforgery token therefore lean solely on SameSite;
    // add [ValidateAntiForgeryToken] to any new cookie-authed, state-changing endpoint.
    var schemes = entraConfigured
        ? new[] { "Bearer", JwtTokenService.SchemeName, ApiTokenAuthHandler.SchemeName, CookieAuthenticationDefaults.AuthenticationScheme }
        : new[] { JwtTokenService.SchemeName, ApiTokenAuthHandler.SchemeName, CookieAuthenticationDefaults.AuthenticationScheme };
    options.AddPolicy("ApiUser", p =>
        p.RequireAuthenticatedUser().AddAuthenticationSchemes(schemes));
    options.AddPolicy("WebUser", p =>
        p.RequireAuthenticatedUser()
         .AddAuthenticationSchemes(CookieAuthenticationDefaults.AuthenticationScheme));
});

// Guard state-changing web POSTs. API clients using Bearer tokens are exempt
// by adding [IgnoreAntiforgeryToken] on those specific endpoints or by simply
// omitting the token header when using JWT (the middleware only enforces
// when a cookie session is present).
builder.Services.AddAntiforgery(o => o.HeaderName = "X-XSRF-TOKEN");

// DataProtection keys must persist across container restarts — otherwise
// every existing Webhook.SecretEncrypted, AiGateway.ApiKeyEncrypted, and
// SignatureParticipant token stash becomes undecryptable when Azure App
// Service recycles the instance. On App Service Linux the app runs from
// /home/site/wwwroot and /home is backed by Azure Files (persistent);
// anywhere ELSE on the container filesystem is ephemeral.
// v1.10.21 hardening: try harder to land on a persistent path AND log
// clearly where we landed, so operators can catch mis-configuration.
{
    var keysPath = builder.Configuration["DataProtection:KeysPath"];
    var configured = !string.IsNullOrWhiteSpace(keysPath);
    if (!configured)
    {
        // v1.10.26: Zurück zum PRE-v1.10.21-Verhalten (ContentRoot-relativ).
        // Der /home-Pfad in v1.10.21 hat auf Marcus' App Service offenbar
        // Sekundäreffekte ausgelöst (existierende Keys blieben nicht lesbar).
        // Wer /home/data/dp-keys will, setzt DataProtection__KeysPath explizit
        // in den App-Settings.
        keysPath = Path.Combine(
            builder.Environment.ContentRootPath,
            "..", "..", "data", "dp-keys");
    }
    // Normalize
    keysPath = Path.GetFullPath(keysPath!);
    bool persistent = false;
    try
    {
        Directory.CreateDirectory(keysPath);
        // Sanity write — if this throws we're on a read-only FS and the
        // whole scheme falls back to in-memory keys (which regenerate on
        // every restart). Log that loudly.
        var testFile = Path.Combine(keysPath, ".nimshare-dp-write-test");
        File.WriteAllText(testFile, DateTimeOffset.UtcNow.ToString("o"));
        File.Delete(testFile);
        persistent = true;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"[STARTUP] DataProtection keys directory '{keysPath}' NOT writable: {ex.Message}. Encrypted values (API keys, tokens) will be LOST on every restart. Fix: set App-Setting DataProtection__KeysPath to a persistent path (e.g. /home/data/dp-keys on Azure App Service).");
    }
    try
    {
        builder.Services.AddDataProtection()
            .SetApplicationName("NimShare")
            .PersistKeysToFileSystem(new DirectoryInfo(keysPath));
        int keyCount = 0;
        try { if (Directory.Exists(keysPath)) keyCount = Directory.GetFiles(keysPath, "*.xml").Length; } catch { }
        Console.WriteLine($"[STARTUP] DataProtection KeysPath={keysPath} (configured={configured}, persistent={persistent}). Existing key files: {keyCount}.");
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"[STARTUP] DataProtection PersistKeysToFileSystem failed for '{keysPath}': {ex.Message}. Falling back to ephemeral (in-memory) keys — encrypted values will not survive a restart.");
        builder.Services.AddDataProtection().SetApplicationName("NimShare");
    }
}

// SameSite=Strict on the auth cookie combined with SameOrigin JSON APIs
// gives us CSRF protection for API endpoints: a cross-site attacker cannot
// send the cookie AND cross-origin form-encoded POSTs won't hit our
// [FromBody]-only actions. MVC form endpoints still use per-action
// [ValidateAntiForgeryToken] plus @Html.AntiForgeryToken() in the view.

// ── Localization (EFIGS + Dutch) ────────────────────────────────────────────
var supportedCultures = new[] { "en", "de", "fr", "it", "es", "nl" }
    .Select(c => new CultureInfo(c))
    .ToArray();
builder.Services.AddLocalization(o => o.ResourcesPath = "Resources");
builder.Services.Configure<RequestLocalizationOptions>(o =>
{
    // Falls back to English if the browser advertises a culture we don't ship.
    o.DefaultRequestCulture = new RequestCulture("en");
    o.SupportedCultures = supportedCultures;
    o.SupportedUICultures = supportedCultures;
    // Priority: 1) ?ui-culture=xx query, 2) cookie the user picked, 3) Accept-Language
    // header from the browser. QueryString + Cookie are already inserted at 0 and 1
    // by AddRequestLocalization; the built-in AcceptLanguageHeader provider handles
    // step 3 and stays the last resort before DefaultRequestCulture.
    o.RequestCultureProviders.Insert(0, new QueryStringRequestCultureProvider());
    o.RequestCultureProviders.Insert(1, new CookieRequestCultureProvider());
    // v1.10.34 — public share/sign/upload-request landings ignore the cookie
    // and follow the visitor's browser language instead. See
    // PublicPathBrowserLanguageProvider for the rationale. Inserted at
    // position 0 so it wins over query+cookie IF the query didn't set one
    // — but it also honours ?ui-culture= itself, so a language-pill click
    // on the landing keeps working.
    o.RequestCultureProviders.Insert(0, new NimShare.Api.Middleware.PublicPathBrowserLanguageProvider());
});

// ── MVC / Razor Pages / API ────────────────────────────────────────────────
builder.Services
    .AddControllersWithViews(mvc =>
    {
        // Global scope guard for personal API tokens: unsafe HTTP verbs on
        // any endpoint require the token to have at least one write/manage/*
        // scope. Cookie / JWT / Entra sessions carry no scope claims and
        // pass through. This is the ONLY correct way to register a filter
        // globally — via MvcOptions.Filters, not raw DI.
        mvc.Filters.Add<NimShare.Api.Services.ApiTokenMethodGuard>();
    })
    .AddViewLocalization()
    .AddDataAnnotationsLocalization(o =>
    {
        o.DataAnnotationLocalizerProvider = (_, factory) => factory.Create(typeof(SharedResources));
    })
    .AddMicrosoftIdentityUI();

builder.Services.AddRazorPages()
    .AddViewLocalization()
    .AddMicrosoftIdentityUI();

// Rate limiting for public share/upload endpoints — brute-force defence.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    // v1.10.175: 240 hits/min/IP. Vorher waren es 30 — das reichte nicht mal
    // für eine Album-Landing mit vielen Fotos, weil jede Grid-Kachel ein
    // /media/-GET triggert (44 Fotos = 44 Requests + Landing + Beacon = 46).
    // Beim Reload → sofort >30 → 429 für den User, obwohl er nichts falsch
    // gemacht hat. 240/min gibt Kapazität für ~50 Album-Kacheln × 4 Reloads
    // pro Minute pro Client. Missbrauch (Slug-Brute-Force o.ä.) wird trotzdem
    // begrenzt — 4/s im Mittel sind für einen menschlichen User locker, für
    // einen Scanner deutlich zu wenig.
    o.AddPolicy("public-share", ctx =>
        System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: ctx.Connection.RemoteIpAddress?.ToString() ?? "anon",
            factory: _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
            {
                PermitLimit = 240,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }));
    // v1.12.25 (SECURITY): enges IP-Limit für alle Anmelde-Endpunkte (Login,
    // 2FA, Setup, Passwort-Reset) — vorher ungedrosselt. 20/min reichen für
    // Tippfehler und mehrere Geräte hinter einer NAT-Adresse.
    o.AddPolicy("auth", ctx =>
        System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: ctx.Connection.RemoteIpAddress?.ToString() ?? "anon",
            factory: _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }));
    // v1.12 (Review F2): enger Limiter für den teuren KI-Auto-Branding-Endpoint
    // (Domain-Fetch + AI-Call + Blob + DB-Row pro Aufruf) — pro User (Fallback IP).
    o.AddPolicy("ai-branding", ctx =>
        System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: ctx.User?.Identity?.Name ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "anon",
            factory: _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }));
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    // Only include real API endpoints; the Razor/MVC HTML pages have no
    // explicit HTTP verb attributes and would trip the Swagger generator.
    c.DocInclusionPredicate((_, api) =>
        (api.RelativePath ?? "").StartsWith("api/", StringComparison.OrdinalIgnoreCase));
    c.SwaggerDoc("v1", new() { Title = "NimShare API", Version = "v1" });
    // v1.12.25: viele Controller haben gleichnamige verschachtelte Request-Typen
    // (CreateReq …) — ohne eindeutige Ids brach die Swagger-Erzeugung ab.
    c.CustomSchemaIds(t => (t.FullName ?? t.Name).Replace("NimShare.Api.Controllers.", "").Replace('+', '.'));
});

// ── App services ───────────────────────────────────────────────────────────
// v1.10.179: BlobStorageService MUSS Singleton sein. Als Scoped kreiert jeder
// Request einen neuen BlobServiceClient + HttpClient → Azure App Service Linux
// hat 128 SNAT-Ports pro Instanz mit 240s idle-timeout → unter Last blockieren
// neue Outbound-Calls stumm für Minuten. Marcus's v1.10.177-Regression („/browse
// braucht 40-60s, Thumb-Kacheln bleiben ewig grau ohne Fehler") war exakt das.
// BlobServiceClient ist thread-safe, BlobStorageService hat keinen mutierbaren
// Instanz-Zustand — Singleton passt.
builder.Services.AddSingleton<IBlobStorageService, BlobStorageService>();
builder.Services.AddSingleton<ITimeService, TimeService>();
builder.Services.AddScoped<ISlugService, SlugService>();
builder.Services.AddSingleton<IIpHashService, IpHashService>();
// v1.10.42 — GeoIp-Auflösung für Signatur-Audit + Link-Report.
// v1.11.15: Default war "Null" (kein externer Call) und der Opt-in-Key
// "NimShare:GeoIp:Provider=IpApiCo" wurde nie gesetzt — Marcus sah deshalb
// Länder/Städte/Herkunfts-ISP im Report seit Tag 1 komplett leer, obwohl
// das Feature längst gebaut war. Jetzt umgekehrt: Default ist aktiv (HTTPS,
// kein Key, IP verlässt den Server nur kurzzeitig, wird nicht gespeichert
// — DSGVO-neutral, siehe GeoIpService-Doku); explizit
// "NimShare:GeoIp:Provider=Disabled" setzen zum Abschalten.
// v1.11.41: Provider ipapi.co → ipwho.is gewechselt — ipapi.co's Gratis-
// Tier lehnte praktisch jeden Request mit HTTP 200 + Error-JSON ab
// (verifiziert), weshalb Land/Stadt trotz aktivem Feature leer blieben.
{
    var geoProvider = builder.Configuration["NimShare:GeoIp:Provider"];
    if (string.Equals(geoProvider, "Disabled", StringComparison.OrdinalIgnoreCase))
        builder.Services.AddSingleton<IGeoIpService, NullGeoIpService>();
    else
        builder.Services.AddSingleton<IGeoIpService, IpWhoIsGeoIpService>();
}
builder.Services.AddSingleton<IPasswordHasher, BcryptPasswordHasher>();
builder.Services.AddSingleton<IQrCodeService, QrCodeService>();
builder.Services.AddScoped<ILinkAccessService, LinkAccessService>();
builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
builder.Services.AddScoped<ILocalAuthService, LocalAuthService>();
builder.Services.AddScoped<IFileAccessService, FileAccessService>();
builder.Services.AddScoped<IFolderService, FolderService>();
builder.Services.AddScoped<IReportingService, ReportingService>();
builder.Services.AddScoped<IBackupService, BackupService>();
// v1.10.153: NimShare-Instance-Root-CA — signiert alle in-app-erzeugten
// User-Signing-Certs (Weg A für „intern gültig"-Trust).
builder.Services.AddScoped<IInstanceCaService, InstanceCaService>();
// v1.10.163: OneDrive-Import-Konnektor (Roadmap-Punkt „Konnektoren als
// Import-Tool"). appsettings.json muss Connectors:OneDrive:{ClientId,
// ClientSecret, Tenant} setzen; ohne diese Config schlägt der Service
// erst beim ersten OAuth-Redirect fehl (nicht beim Start).
builder.Services.AddScoped<IConnectorService, OneDriveConnectorService>();
builder.Services.AddSingleton<ISignerCertReader, SignerCertReader>();
builder.Services.AddScoped<IActivityLogger, ActivityLogger>();
builder.Services.AddScoped<IUserNotifier, UserNotifier>();
builder.Services.AddSingleton<ITotpService, TotpService>();
builder.Services.AddSingleton<ITotpChallengeStore, TotpChallengeStore>();
builder.Services.AddScoped<ISignaturePdfService, SignaturePdfService>();
builder.Services.AddSingleton<IPdfSignatureService, PdfSignatureService>();
builder.Services.AddScoped<ISignatureFinalizerService, SignatureFinalizerService>();
builder.Services.AddHostedService<SignatureReminderService>();
builder.Services.AddSingleton<IWebhookDispatcher, WebhookDispatcher>();

// ApiTokenMethodGuard is applied globally via MvcOptions.Filters above (line ~164).
// It needs to be resolvable from DI as an ActionFilter.
builder.Services.AddScoped<NimShare.Api.Services.ApiTokenMethodGuard>();
builder.Services.AddHostedService<RecurringUploadReopenerService>();
// v1.11.50: räumt abgelaufene, nicht-permanente Links/Upload-Requests
// stündlich weg — siehe ExpiredLinkCleanupService-Doku.
builder.Services.AddHostedService<ExpiredLinkCleanupService>();
// v1.12.25 (Z8): gemeinsamer Lösch-Dienst + Papierkorb-Frist.
builder.Services.AddScoped<IFilePurgeService, FilePurgeService>();
builder.Services.AddSingleton<TrashRetentionService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<TrashRetentionService>());
// v1.12.25 (Z9): offene KI-Aufträge nach Neustart nachholen.
builder.Services.AddHostedService<AiCatchUpService>();

// Session cookie backs the 2FA setup + login-challenge stashes.
builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession(o =>
{
    o.IdleTimeout = TimeSpan.FromMinutes(10);
    o.Cookie.HttpOnly = true;
    o.Cookie.IsEssential = true;
    o.Cookie.SameSite = SameSiteMode.Lax;
});
builder.Services.AddHttpClient();
// v1.12 — dedizierter Client fürs KI-Auto-Branding (Kunden-Domain abrufen):
// AllowAutoRedirect=false, damit eine als "öffentlich" validierte Domain nicht
// per 3xx auf eine interne IP umleiten kann (SSRF). Der AiBrandingController
// folgt Redirects manuell und prüft JEDEN Hop erneut mit SsrfGuard.
builder.Services.AddHttpClient("brandfetch", c =>
    {
        c.Timeout = TimeSpan.FromSeconds(10);
        // v1.12.8 (Audit): MaxResponseContentBufferSize greift NUR im gepufferten
        // Modus (ResponseContentRead). FetchGuardedAsync liest mit
        // ResponseHeadersRead — der ECHTE OOM-Schutz ist dort ReadBoundedAsync
        // (Stream, harter Byte-Stop). Diese Property bleibt nur als zweite
        // Verteidigungslinie für etwaige künftige gepufferte Aufrufe stehen.
        c.MaxResponseContentBufferSize = 8_000_000;
    })
    // v1.12.28 (Codecheck 2): gepinnter Handler wie bei Webhooks — prüft die tatsächlich
    // angewählte IP (DNS-Rebinding zwischen Prüfung und Verbindung).
    .ConfigurePrimaryHttpMessageHandler(() => SsrfGuard.CreatePinnedHandler());
// v1.12.25 (SECURITY, S8): Webhooks folgen keinen Redirects mehr und
// verbinden nur zu öffentlichen IPs (Prüfung beim Verbindungsaufbau).
builder.Services.AddHttpClient("nimshare-webhook")
    .ConfigurePrimaryHttpMessageHandler(() => SsrfGuard.CreatePinnedHandler());
builder.Services.AddScoped<IEmailGatewayService, EmailGatewayService>();
builder.Services.AddScoped<IAiGatewayService, AiGatewayService>();
builder.Services.AddSingleton<IAiPostProcessor, AiPostProcessor>();
// v1.10.70: Office-Preview (DOCX/XLSX/PPTX → PDF via LibreOffice-headless).
// Scoped weil er den scoped IBlobStorageService braucht. Concurrency ist
// intern per statischer SemaphoreSlim(2) geregelt.
builder.Services.AddScoped<IOfficePreviewService, OfficePreviewService>();
// v1.10.174: Server-Thumbnails für Album-Landings. HEIC → JPEG via Magick.NET,
// gecacht im Blob unter `thumbs/{fileId:N}/{size}.jpg`. Concurrency intern
// v1.10.191: Gallery-Perf-Redesign — ThumbnailService hält jetzt nur noch
// die Channel-Queue + Dedup-Map (Singleton), der ThumbnailWorker
// (BackgroundService) baut die Thumbs mit genau einem Consumer-Loop.
// Kein Task.Run-Sterben, kein Semaphor-Timeout mehr — Jobs warten in der
// Queue beliebig lang und überleben via Backfill sogar Container-Restarts.
builder.Services.AddSingleton<ThumbnailService>();
builder.Services.AddSingleton<IThumbnailService>(sp => sp.GetRequiredService<ThumbnailService>());
builder.Services.AddHostedService<ThumbnailWorker>();
// v1.10.183: Album-ZIP-Cache. Singleton damit die Dedup-Map über Requests
// hinweg gilt und der Blob-Client (Singleton) nicht bei jedem Warmup neu
// aufgebaut wird.
builder.Services.AddSingleton<IAlbumZipCache, AlbumZipCache>();
// v1.11.0: Subdomain-Sharing — Settings-Cache + Slug-Validierung + CF-Setup.
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<ISubdomainShareService, SubdomainShareService>();
// v1.10.178: EXIF-GPS-Reader für die Album-Landing-Karte.
builder.Services.AddScoped<IExifGpsReader, ExifGpsReader>();
// v1.10.82: App-Store-Blocker — Account-Löschung + UGC-Moderation
builder.Services.AddScoped<IUserDeletionService, UserDeletionService>();
builder.Services.AddScoped<IModerationService, ModerationService>();
// The old SmtpNotificationService is replaced by the gateway-backed adapter so
// existing callers (link download/upload notifications, "send by email" button)
// route through the persisted, per-tenant email configuration.
builder.Services.AddScoped<INotificationService, GatewayBackedNotificationService>();

builder.Services.AddHttpContextAccessor();

var app = builder.Build();

// Wire the extension-method holder so Razor views can call `.ToDisplay()`
// on any DateTimeOffset without threading ITimeService through every model.
// Catch anything — a broken TimeService must NEVER take the whole app
// down at startup; extension falls back to UTC-formatted output.
try
{
    NimShare.Api.Services.TimeDisplay.Register(
        app.Services.GetRequiredService<NimShare.Api.Services.ITimeService>());
}
catch (Exception ex)
{
    Console.Error.WriteLine($"[STARTUP] TimeService registration failed: {ex.Message}. Timestamps will fall back to raw UTC.");
}

// Refuse to boot in Production with the default IP-hash salt — otherwise
// visitor IPs would be pseudonymised with a public constant, and anyone who
// dumps the DB could rainbow-table them back.
if (!app.Environment.IsDevelopment())
{
    var salt = builder.Configuration["IpHash:Salt"];
    if (string.IsNullOrEmpty(salt) || salt == "override-with-env-var-in-production" || salt == "change-me-in-production")
    {
        throw new InvalidOperationException(
            "IpHash:Salt is still the default. Set it via IpHash__Salt env var or Key Vault before running outside Development.");
    }
}

// ── Migrations + container bootstrap ───────────────────────────────────────
// Wrapped in try/catch so a failed migration doesn't kill Kestrel entirely
// (which produces Azure's opaque "site can't process the request now" page
// and leaves the operator blind). Instead we log to stderr — Azure Log Stream
// / App Service log will show the actual EF exception.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<NimShareDbContext>();
    // Migrate with retry — on Azure Files, the SMB mount can be momentarily
    // unavailable at cold start, which used to abort the whole boot with
    // "unable to open database file". v1.12.16: 8 Versuche mit wachsenden
    // Abständen (2+4+…+14 s ≈ 56 s Karenz) — die alten 6×2 s (≈12 s) waren
    // bei einem Kaltstart MIT frischem Image-Pull nachweislich zu kurz
    // (2026-09-13: alle 6 Versuche verloren, DB kam Sekunden später hoch).
    var migrationSucceeded = false;
    for (int attempt = 1; attempt <= 8; attempt++)
    {
        try
        {
            // v1.12.24: Neuinstallation (komplett leere DB) → aktuelles Schema
            // direkt aus dem Modell anlegen und alle Migrationen stempeln.
            // Bestands-DBs (Produktion) sind davon nicht betroffen.
            await BootstrapFreshSqliteDatabaseAsync(db);
            // Rescue path 1: catch-up any columns that never made it in
            // during the "MigrationsAssembly was wrong" era. Idempotent.
            await RepairSqliteMissingColumnsAsync(db, scope.ServiceProvider);
            // Rescue path 2: baseline-stamp __EFMigrationsHistory when
            // it's empty on an already-populated schema. Without this,
            // MigrateAsync now (with the corrected MigrationsAssembly)
            // sees every V17x/V18x as "pending" and crashes on the first
            // CREATE TABLE / ADD COLUMN whose target already exists.
            await BaselineSqliteIfNeededAsync(db, scope.ServiceProvider);
            // v1.10.108: MUSS vor MigrateAsync laufen. DBs, die v1.10.106
            // sahen, haben Folders.IsPrivate bereits per Rescue-ALTER —
            // aber KEINEN V184-History-Eintrag (die Migration war damals
            // wegen fehlender Attribute unsichtbar). Ohne den Stamp würde
            // MigrateAsync V184 erneut anwenden → "duplicate column name"
            // → Migration-Loop bricht ab und JEDE künftige Migration
            // (V185+) bliebe für immer liegen.
            await EnsureFolderIsPrivateColumnAsync(db);
            // v1.10.160: Vor MigrateAsync die pending-Liste loggen — damit
            // die Historie „welche Migration hat gerade wann/wo geklemmt?"
            // im Container-Log nachvollziehbar bleibt. Der bisher stille
            // Ablauf hat u.a. dazu geführt, dass V184/V185/V186 unbemerkt
            // ausblieben und erst durch User-Fehler auffielen.
            var pendingBefore = (await db.Database.GetPendingMigrationsAsync()).ToList();
            if (pendingBefore.Count > 0)
                Console.Error.WriteLine($"[STARTUP] Pending migrations before Migrate: {pendingBefore.Count} → {string.Join(", ", pendingBefore)}");
            else
                Console.Error.WriteLine("[STARTUP] No pending migrations — DB already at current schema.");
            // v1.10.161: Generischer Pre-Stamp — für jede pending Migration,
            // die genau eine schon existierende Tabelle oder nur schon
            // existierende Spalten anlegen will, stempelt sie in die
            // History (ohne CREATE TABLE/ADD COLUMN erneut zu senden).
            // Damit erledigen sich die drei bisherigen ad-hoc Rescue-Pfade
            // (Folders.IsPrivate/LinkEntries/InstanceCas) systematisch für
            // alle künftigen Migrations desselben Musters.
            // v1.12.25: Migrationen V177–V211 sind zu V212_Baseline gebündelt.
            // Bestands-DBs bekommen die Basis nur eingetragen (nach Prüfung
            // jeder Tabelle/Spalte gegen das Modell), nie ausgeführt.
            await StampBaselineOverExistingSchemaAsync(db);
            await PreStampAlreadyAppliedMigrationsAsync(db);
            await db.Database.MigrateAsync();
            var pendingAfter = (await db.Database.GetPendingMigrationsAsync()).ToList();
            if (pendingAfter.Count > 0)
            {
                Console.Error.WriteLine($"[STARTUP] ⚠ After Migrate STILL pending: {string.Join(", ", pendingAfter)} — Rescue-Pfade (EnsureXxxTable) müssen greifen!");
                NimShare.Api.Controllers.StartupState.Add(
                    "Pending migrations after MigrateAsync: " + string.Join(", ", pendingAfter));
            }
            else if (pendingBefore.Count > 0)
            {
                Console.Error.WriteLine($"[STARTUP] ✓ MigrateAsync applied all {pendingBefore.Count} pending migrations cleanly.");
            }
            migrationSucceeded = true;
            break;
        }
        catch (Microsoft.Data.Sqlite.SqliteException sx) when (attempt < 8)
        {
            Console.Error.WriteLine($"[STARTUP] Migration attempt {attempt}/8 failed with SQLite error: {sx.Message}. Retrying in {attempt * 2} s…");
            await Task.Delay(TimeSpan.FromSeconds(attempt * 2));
        }
        catch (Exception ex)
        {
            // v1.10.160: bei Non-Sqlite-Exception mehr Kontext geben — WELCHE
            // Migration hat den Fehler ausgelöst? Vorher wurde nur ex.Message
            // geschrieben, ohne die Migration-Liste — der Root-Cause blieb im
            // Dunklen (zuletzt aufgefallen bei V186 in v1.10.153).
            try
            {
                var stillPending = (await db.Database.GetPendingMigrationsAsync()).ToList();
                Console.Error.WriteLine("[STARTUP] Database migration failed. Still pending: " + string.Join(", ", stillPending));
            }
            catch { /* GetPendingMigrations kann selbst fehlschlagen wenn DB nicht erreichbar */ }
            Console.Error.WriteLine("[STARTUP] Database migration failed: " + ex);
            var logger = scope.ServiceProvider.GetService<ILoggerFactory>()?.CreateLogger("Startup");
            logger?.LogCritical(ex, "Database migration failed — app will run against the current DB schema and may 500 on any query that touches unmigrated tables.");
            NimShare.Api.Controllers.StartupState.Add("Migration failure: " + ex.Message);
            break;
        }
    }

    // v1.12.16: Verliert der Boot das Azure-Files-Mount-Rennen trotz aller
    // Versuche, lief KEINE Migration — bisher blieb das bis zum nächsten
    // Restart so (Risiko: ein Release MIT Migration liefe gegen ein altes
    // Schema) und die Startup-Warnung stand dauerhaft im Banner, obwohl die
    // DB Sekunden später gesund war. Jetzt: Hintergrund-Reconcile in großen
    // Abständen — sobald die DB erreichbar ist, laufen die Migrationen nach
    // und die "Migration failure"-Warnung entfernt sich selbst.
    // WICHTIG: eigener Scope pro Versuch (der Boot-Scope ist dann disposed).
    if (!migrationSucceeded)
    {
        _ = Task.Run(async () =>
        {
            foreach (var delaySec in new[] { 30, 60, 120, 300, 600 })
            {
                await Task.Delay(TimeSpan.FromSeconds(delaySec));
                try
                {
                    using var lateScope = app.Services.CreateScope();
                    var lateDb = lateScope.ServiceProvider.GetRequiredService<NimShareDbContext>();
                    // v1.12.19 (Audit): auch die Rescue-Routinen nachholen, die
                    // beim verlorenen Mount-Rennen ebenfalls fehlgeschlagen sind
                    // (liefen im Boot NACH dem Retry-Loop, gegen dieselbe tote DB).
                    await EnsureForensicColumnsAsync(lateDb);
                    await EnsureLinkEntriesTableAsync(lateDb);
                    await EnsureInstanceCasTableAsync(lateDb);
                    await EnsureGalleryColumnsAsync(lateDb);
                    await RepairDuplicateFolderRootsAsync(lateDb);
                    await RepairSqliteMissingColumnsAsync(lateDb, lateScope.ServiceProvider);
                    await BaselineSqliteIfNeededAsync(lateDb, lateScope.ServiceProvider);
                    await EnsureFolderIsPrivateColumnAsync(lateDb);
                    await PreStampAlreadyAppliedMigrationsAsync(lateDb);
                    await lateDb.Database.MigrateAsync();
                    var stillPending = (await lateDb.Database.GetPendingMigrationsAsync()).ToList();
                    if (stillPending.Count == 0)
                    {
                        NimShare.Api.Controllers.StartupState.RemoveMigrationFailures();
                        Console.Error.WriteLine($"[STARTUP] ✓ Später Migrations-Reconcile nach {delaySec}s erfolgreich — Startup-Warnung entfernt.");
                        return;
                    }
                    Console.Error.WriteLine($"[STARTUP] Später Reconcile: MigrateAsync lief, aber noch pending: {string.Join(", ", stillPending)}");
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[STARTUP] Später Migrations-Reconcile (Warteschritt {delaySec}s) weiter erfolglos: {ex.Message}");
                }
            }
        });
    }

    // v1.10.45 — Column-Backfill AUßERHALB des Retry-Loops, damit er auch
    // dann läuft wenn MigrateAsync selber gebrochen ist (retry gescheitert).
    // In v1.10.44 stand er im try, wurde also bei MigrateAsync-Fehler
    // umgangen. Der Backfill ist idempotent, kann jederzeit laufen und
    // fixt die "no such column: s.City"-Fehler die trotz Deploy blieben.
    try
    {
        Console.Error.WriteLine("[STARTUP] Running EnsureForensicColumnsAsync…");
        await EnsureForensicColumnsAsync(db);
        Console.Error.WriteLine("[STARTUP] EnsureForensicColumnsAsync done.");
        // v1.10.106: Rescue für Folders.IsPrivate. In v1.10.104 landete die
        // V184-Migration ohne [DbContext]/[Migration]-Attribute im Repo —
        // MigrateAsync hat sie beim Assembly-Scan uebersprungen, Column
        // fehlt in prod-DBs. Idempotent, laeuft ab jetzt bei jedem Start.
        Console.Error.WriteLine("[STARTUP] Running EnsureFolderIsPrivateColumnAsync…");
        await EnsureFolderIsPrivateColumnAsync(db);
        Console.Error.WriteLine("[STARTUP] EnsureFolderIsPrivateColumnAsync done.");
        // v1.10.121: Rescue für die LinkEntries-Tabelle (Linksammlung, V185).
        // Auf DBs, bei denen der MigrateAsync-Loop wegen eines V184-Replays
        // („duplicate column IsPrivate") abbrach, wurde V185 nie angewandt →
        // „no such table: LinkEntries"-500 in Web + iOS. Idempotentes
        // CREATE TABLE IF NOT EXISTS + History-Stamp, läuft ab jetzt bei
        // jedem Start und ausserhalb des Retry-Loops.
        Console.Error.WriteLine("[STARTUP] Running EnsureLinkEntriesTableAsync…");
        await EnsureLinkEntriesTableAsync(db);
        Console.Error.WriteLine("[STARTUP] EnsureLinkEntriesTableAsync done.");
        // v1.10.155: Rescue für die InstanceCas-Tabelle (Instance-Root-CA, V186).
        // Analog zu V185 — auf Bestands-DBs, die V186 nicht angewandt bekommen
        // haben (z.B. wenn MigrateAsync silent an einer vorigen Migration abbrach)
        // fehlt InstanceCas → jeder Cert-Generate-Aufruf crasht mit
        // „no such table: InstanceCas". Idempotent + History-Stamp.
        Console.Error.WriteLine("[STARTUP] Running EnsureInstanceCasTableAsync…");
        await EnsureInstanceCasTableAsync(db);
        Console.Error.WriteLine("[STARTUP] EnsureInstanceCasTableAsync done.");
        // v1.10.166: Rescue für Folders.Kind + ShareLinks.AllowUploads (V189).
        // Beide sind NOT NULL DEFAULT 0 → EnsureForensicColumnsAsync taugt
        // dafür nicht (NULL-only), also parallele Standalone-Routine. Analog
        // zu EnsureFolderIsPrivateColumnAsync — idempotent.
        Console.Error.WriteLine("[STARTUP] Running EnsureGalleryColumnsAsync…");
        await EnsureGalleryColumnsAsync(db);
        Console.Error.WriteLine("[STARTUP] EnsureGalleryColumnsAsync done.");
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("[STARTUP] EnsureForensicColumnsAsync threw: " + ex);
    }

    // v1.10.48: einmalige Aufräum-Pass für alte Duplikate von "Scope-Root"-
    // Ordnern (ParentFolderId==null) pro (Scope, OwnerUserId, OwnerGroupId).
    // v1.10.37/38 haben Anzeige+Navigation entkoppelt, aber die DB behält die
    // Dubletten. Diese Funktion re-parented alle nicht-offiziellen Roots
    // unter den offiziellen (ältesten) Root. Idempotent — bei sauberen DBs
    // findet sie keine Kandidaten.
    try
    {
        Console.Error.WriteLine("[STARTUP] Running RepairDuplicateFolderRootsAsync…");
        await RepairDuplicateFolderRootsAsync(db);
        Console.Error.WriteLine("[STARTUP] RepairDuplicateFolderRootsAsync done.");
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("[STARTUP] RepairDuplicateFolderRootsAsync threw: " + ex);
    }

    // WAL journal mode lets readers proceed while a writer holds the lock,
    // which stops "upload complete" from freezing the /browse pages. 15 s
    // busy_timeout absorbs brief lock contention (each connection retries
    // automatically before surfacing SQLITE_BUSY). Best-effort — never fatal.
    try
    {
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=15000; PRAGMA synchronous=NORMAL;");
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("[STARTUP] Could not set WAL / busy_timeout PRAGMAs: " + ex.Message);
    }
}

// Ensuring the blob container exists can take 30+ s of retry when the storage
// endpoint isn't reachable (dev without Azurite, prod during a brief outage).
// Fire-and-forget so Kestrel starts serving immediately.
// v1.10.46 — Rescue-Pass für gestrandete Signatur-Vorgänge.
// Marcus's Fall: er hat einen Vorgang unterschrieben, aber der Finalizer
// lief nicht durch (Exception, Timeout, oder Row-Refresh-Miss). Der
// SignatureRequest steht auf Status=Sent obwohl alle Participants schon
// Signed sind → er landet in "In Bearbeitung" statt "Abgeschlossen",
// keine Complete-Mail geht raus. Beim Startup scannen wir alle Sent-
// Vorgänge und retry-triggern den Finalizer für die, wo tatsächlich
// alles fertig ist. Fire-and-forget, damit Kestrel nicht wartet.
_ = Task.Run(async () =>
{
    // Kleiner Delay, damit die App zuerst richtig hochkommt bevor wir
    // den Background-Finalizer belasten (der Blob-SAS + PDF-Merge macht).
    await Task.Delay(TimeSpan.FromSeconds(10));
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<NimShareDbContext>();
    var finalizer = scope.ServiceProvider.GetRequiredService<ISignatureFinalizerService>();
    var log = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    try
    {
        var stuck = await db.SignatureRequests
            .Where(r => r.Status == SignatureRequestStatus.Sent)
            .Include(r => r.Participants)
            .ToListAsync();
        var candidates = stuck.Where(r => r.Participants.All(SignatureCompletion.IsDone)).ToList();
        if (candidates.Count > 0)
        {
            log.LogInformation("[STARTUP] Retrying finalize for {Count} stuck signature request(s).", candidates.Count);
            foreach (var r in candidates)
            {
                try { await finalizer.TryFinalizeAsync(r.Id); }
                catch (Exception ex) { log.LogWarning(ex, "Retry-finalize threw for {Id}", r.Id); }
            }
        }
    }
    catch (Exception ex)
    {
        log.LogWarning(ex, "[STARTUP] Retry-finalize pass failed.");
    }
});

_ = Task.Run(async () =>
{
    using var scope = app.Services.CreateScope();
    var blobs = scope.ServiceProvider.GetRequiredService<IBlobStorageService>();
    var log = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    try { await blobs.EnsureContainerAsync(); }
    catch (Exception ex)
    {
        log.LogWarning(ex, "Could not ensure blob container — is the storage connection configured?");
    }
    // v1.10.166: CORS-Rule setzen, falls sie noch nicht existiert. Ohne
    // CORS blockt der Browser den SAS-PUT und der User sieht nur
    // „CORS/Netzwerk (PUT geblockt vor Response)". Idempotent.
    try { await blobs.EnsureCorsAsync(); }
    catch (Exception ex)
    {
        log.LogWarning(ex, "Could not ensure blob CORS — Browser-Uploads koennten scheitern.");
    }
});

// ── Pipeline ───────────────────────────────────────────────────────────────
if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
    app.UseSwagger();
    app.UseSwaggerUI();
}
else
{
    app.UseExceptionHandler("/error");
    // Sits just inside the exception handler so transient Sqlite failures get
    // one automatic retry before the 503 page ever appears.
    app.UseMiddleware<SqliteRecoveryMiddleware>();
    app.UseHsts();
}

// Behind Azure App Service the app is on plain HTTP inside the container; the
// front-door proxy terminates TLS. Trust the forwarded headers so Request.Scheme
// reflects the outside "https" and generated redirect URIs match reality.
var fwd = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
    // Only honour a single hop (the front-door proxy) so a client cannot smuggle a chain of
    // spoofed X-Forwarded-For entries.
    ForwardLimit = 1,
};
fwd.KnownIPNetworks.Clear();
fwd.KnownProxies.Clear();
// v1.11.81: Ohne bekannte Proxys akzeptiert ASP.NET X-Forwarded-* von JEDEM Aufrufer — damit
// lässt sich die Client-IP fälschen. Das untergräbt sowohl die IP-basierte Rate-Limit-Partition
// der "public-share"-Policy (Brute-Force auf Share-Passwörter) als auch die forensischen
// Signatur-/Link-Audit-IPs. Wer die Front-Door-Adressen kennt, trägt sie als
// ForwardedHeaders:KnownProxies (einzelne IPs) und/oder ForwardedHeaders:KnownNetworks
// (CIDR "ip/prefix", kommagetrennt) ein; dann werden die Header nur von dort akzeptiert.
foreach (var p in (builder.Configuration["ForwardedHeaders:KnownProxies"] ?? "")
             .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    if (System.Net.IPAddress.TryParse(p, out var proxyIp)) fwd.KnownProxies.Add(proxyIp);
foreach (var n in (builder.Configuration["ForwardedHeaders:KnownNetworks"] ?? "")
             .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
{
    var parts = n.Split('/', 2);
    if (parts.Length == 2 && System.Net.IPAddress.TryParse(parts[0], out var netIp) && int.TryParse(parts[1], out var prefix))
        fwd.KnownIPNetworks.Add(new System.Net.IPNetwork(netIp, prefix));
}
if (!app.Environment.IsDevelopment() && fwd.KnownProxies.Count == 0 && fwd.KnownIPNetworks.Count == 0)
    app.Logger.LogWarning("[STARTUP] ForwardedHeaders: no KnownProxies/KnownNetworks configured — X-Forwarded-For is trusted from any client and the source IP can be spoofed (affects rate-limit partitioning and forensic audit IPs). Set ForwardedHeaders__KnownProxies / ForwardedHeaders__KnownNetworks to the front-door ranges.");
app.UseForwardedHeaders(fwd);

// v1.11.81: globale Security-Header (fehlten bisher komplett). nosniff verhindert MIME-
// Sniffing und härtet damit alle Upload-/Avatar-/Landing-Bild-Pfade zusätzlich gegen Stored
// XSS ab; X-Frame-Options schützt vor Clickjacking; Referrer-Policy begrenzt Referer-Leaks.
// Header werden vor dem Response-Start gesetzt, gelten also auch für statische Dateien.
// (Eine restriktive Content-Security-Policy wäre der nächste Schritt, braucht aber einen
// Testlauf gegen die Inline-Skripte der Views — daher hier bewusst noch nicht gesetzt.)
// v1.12.31: Formular-Downloads (POST /s/{slug}, /s/{slug}/f/{id}) leiten per 302 auf eine
// SAS-Adresse im Blob-Speicher weiter. Browser wenden form-action auch auf dieses Ziel an —
// ohne den Speicher-Host in der Regel startete seit v1.12.25 kein Download mehr.
var storageOrigin = app.Services.GetRequiredService<IBlobStorageService>().StorageOrigin;
var csp = "object-src 'none'; base-uri 'self'; form-action 'self' https://login.microsoftonline.com"
    + (string.IsNullOrEmpty(storageOrigin) ? "" : " " + storageOrigin) + "; frame-ancestors 'self'";
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["X-Frame-Options"] = "SAMEORIGIN";
    h["Referrer-Policy"] = "strict-origin-when-cross-origin";
    // v1.12.25: erste, bewusst nicht-brechende CSP-Stufe. Sie verbietet Plugins
    // (<object>/<embed>), fremde <base>-Ziele und Formular-Absendungen an fremde
    // Hosts — ohne die Inline-Skripte der Views anzufassen. script-src folgt,
    // sobald die Inline-Skripte mit Nonces versehen sind.
    h["Content-Security-Policy"] = csp;
    await next();
});

if (!app.Environment.IsDevelopment())
{
    // Only redirect to HTTPS in prod; in dev we run plain HTTP on localhost.
    app.UseHttpsRedirection();
}
app.UseStaticFiles();

// v1.11.0: Subdomain-Sharing — muss VOR UseRouting laufen, weil der Path-
// Rewrite ({slug}.domain/ → /s/{slug}) sonst nach dem Endpoint-Matching käme.
// v1.11.13: UND vor UseRequestLocalization — sonst sieht der
// PublicPathBrowserLanguageProvider (der /s/, /u/, /sign/ prüft) bei einem
// Subdomain-Visit noch den ungerewriteten Root-Pfad "/", greift nicht, und
// die Landing fällt zurück auf ein eventuelles altes Culture-Cookie statt
// die Browser-Sprache des Empfängers zu nehmen wie bei normalen /s/-Links.
app.UseMiddleware<SubdomainShareMiddleware>();

app.UseRequestLocalization();

app.UseRouting();
app.UseRateLimiter();
app.UseMiddleware<CustomDomainMiddleware>();

app.UseAuthentication();
app.UseAuthorization();
app.UseSession();

// Make "is Entra configured?" available to any Razor view.
app.Use((ctx, next) =>
{
    ctx.Items["EntraConfigured"] = entraConfigured;
    return next(ctx);
});

app.MapControllers();
app.MapRazorPages();

// v1.10.161: /health für Uptime-Monitore. 200 wenn alles ok, 503 wenn
// StartupState.Errors etwas gemeldet hat (z.B. pending migrations nach
// MigrateAsync). Ehrliche Signalisierung nach außen — vorher tarnte
// sich eine halb-migrierte App als „läuft".
app.MapGet("/health", (HttpContext ctx) =>
{
    var errors = NimShare.Api.Controllers.StartupState.Errors;
    if (errors.Count == 0) return Results.Ok(new { status = "healthy", version = BuildInfo.Version });
    return Results.Json(
        new { status = "unhealthy", version = BuildInfo.Version, errors },
        statusCode: 503);
}).AllowAnonymous();

app.Run();

// v1.10.44 — idempotenter Column-Backfill für die v1.10.42 forensischen
// Felder. Der eigentliche Weg wäre die V182_ForensicFields Migration —
// die aber wegen der partial-class-ohne-Designer-Auslassung von EF Core
// nicht discovered wurde. Diese Funktion prüft schema-getrieben ob die
// Spalten existieren und fügt sie ansonsten via ALTER TABLE ADD COLUMN
// nach. Reihenfolge:
//   SignatureAudits: Country, City, DeviceType, Timezone
//   ShareLinkAccesses: City, DeviceType, Timezone (CountryCode war schon da)
// Bei einer bereits sauber migrierten DB macht die Funktion nichts.
static async Task EnsureForensicColumnsAsync(NimShareDbContext db)
{
    // Spezifikation: (Tabelle, Spalte, SQLite-Typ)
    var wanted = new (string Table, string Column, string SqliteType)[]
    {
        ("SignatureAudits", "Country", "TEXT"),
        ("SignatureAudits", "City", "TEXT"),
        ("SignatureAudits", "DeviceType", "TEXT"),
        ("SignatureAudits", "Timezone", "TEXT"),
        ("ShareLinkAccesses", "City", "TEXT"),
        ("ShareLinkAccesses", "DeviceType", "TEXT"),
        ("ShareLinkAccesses", "Timezone", "TEXT"),
        // v1.10.50: Per-User Timezone-Preference
        ("Users", "PreferredTimezone", "TEXT"),
        // v1.10.77: optionale Klartext-IP für Signatur-Forensik (DSGVO
        // Art. 6(1)(f), Admin-toggle Signatures:StoreFullIp=true).
        ("SignatureParticipants", "IpAddress", "TEXT"),
        ("SignatureAudits", "IpAddress", "TEXT"),
        // v1.10.156: optionale Klartext-IP für Link-Report-Auswertung.
        // Nur befüllt wenn ShareLinks:StoreFullIp=true (Art. 6(1)(f)).
        ("ShareLinkAccesses", "IpAddress", "TEXT"),
        // v1.10.117: optionale Status-Seiten-URL für die KI-Begrüssung.
        ("AiGateways", "StatusPageUrl", "TEXT"),
        // v1.10.118: Produkt-Filter für die Status-Begrüssung.
        ("AiGateways", "StatusPageProducts", "TEXT"),
        // v1.10.139: „Letzter Login" (DateTimeOffset? → SQLite long/INTEGER via
        // globalem Converter).
        ("Users", "LastLoginAt", "INTEGER"),
        // v1.10.165: Apple-5.1.1(i)-Consent für AI-Verarbeitung.
        ("Users", "AiConsentedAt", "INTEGER"),
        // v1.10.146: Optionales Absender-Zertifikat für Share- und Upload-Links.
        ("ShareLinks", "SigningCertificateId", "TEXT"),
        ("UploadRequests", "SigningCertificateId", "TEXT"),
        // v1.10.178: EXIF-GPS-Koordinaten pro Foto für die Album-Landing-Karte.
        // Beide nullable — Fotos ohne GPS bleiben leer, kein Backfill nötig.
        ("Files", "Latitude", "REAL"),
        ("Files", "Longitude", "REAL"),
    };
    foreach (var w in wanted)
    {
        try
        {
            bool exists;
            var connStr = db.Database.GetConnectionString();
            using var cn = new Microsoft.Data.Sqlite.SqliteConnection(connStr);
            await cn.OpenAsync();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = $"PRAGMA table_info(\"{w.Table}\")";
            exists = false;
            using (var rdr = await cmd.ExecuteReaderAsync())
            {
                while (await rdr.ReadAsync())
                {
                    var name = rdr.GetString(1);
                    if (string.Equals(name, w.Column, StringComparison.OrdinalIgnoreCase))
                    { exists = true; break; }
                }
            }
            if (!exists)
            {
                using var alter = cn.CreateCommand();
                alter.CommandText = $"ALTER TABLE \"{w.Table}\" ADD COLUMN \"{w.Column}\" {w.SqliteType} NULL";
                await alter.ExecuteNonQueryAsync();
                Console.Error.WriteLine($"[STARTUP] Added missing column {w.Table}.{w.Column} (SQLite).");
            }
        }
        catch (Exception ex)
        {
            // Nicht fatal — wenn die Spalte trotzdem nicht angelegt werden kann
            // (Tabelle existiert nicht in der DB, unerwartete DB-Version) soll
            // der App-Start weiterlaufen. Marcus sieht die Fehler im Log.
            Console.Error.WriteLine($"[STARTUP] EnsureForensicColumns for {w.Table}.{w.Column} failed: {ex.Message}");
        }
    }
}

// v1.10.106: Standalone-Rescue fuer Folders.IsPrivate. Die V184-Migration
// hatte in v1.10.104 die [DbContext]/[Migration]-Attribute vergessen, EF
// hat sie beim Scan uebergangen — Column existiert weder in Sqlite noch
// in SqlServer, jede Query auf Folder crasht mit "no such column
// f.IsPrivate". Idempotent: legt die Spalte an, wenn sie fehlt, sonst
// no-op. Anders als EnsureForensicColumnsAsync ist IsPrivate NOT NULL
// DEFAULT 0 (bool), deshalb eigene Routine mit eigenem DDL-Suffix.
static async Task EnsureFolderIsPrivateColumnAsync(NimShareDbContext db)
{
    // v1.10.108: Läuft VOR MigrateAsync. Zwei Aufgaben:
    //  (1) Column nachlegen, falls sie fehlt (DBs, die v1.10.104/105 ohne
    //      funktionierende V184 sahen).
    //  (2) V184 in __EFMigrationsHistory stempeln, sobald die Column da
    //      ist — sonst wendet MigrateAsync die (seit v1.10.106
    //      attributierte) V184 erneut an und stirbt an "duplicate column",
    //      was ALLE künftigen Migrationen blockieren würde.
    // Auf frischen DBs existiert die Folders-Tabelle noch nicht: beide
    // Schritte schlagen fehl bzw. greifen nicht, MigrateAsync legt danach
    // alles regulär inkl. V184 an.
    const string V184 = "20260721145510_V184_FolderIsPrivate";
    try
    {
        var connStr = db.Database.GetConnectionString();
        using var cn = new Microsoft.Data.Sqlite.SqliteConnection(connStr);
        await cn.OpenAsync();
        using var check = cn.CreateCommand();
        check.CommandText = "PRAGMA table_info(\"Folders\")";
        var exists = false;
        using (var rdr = await check.ExecuteReaderAsync())
        {
            while (await rdr.ReadAsync())
            {
                if (string.Equals(rdr.GetString(1), "IsPrivate", StringComparison.OrdinalIgnoreCase))
                { exists = true; break; }
            }
        }
        if (!exists)
        {
            // Auf frischen DBs gibt es die Folders-Tabelle noch nicht —
            // dann wirft ALTER, der catch unten schluckt, MigrateAsync
            // übernimmt. Auf Bestands-DBs legt das die Column nach.
            using var alter = cn.CreateCommand();
            alter.CommandText = "ALTER TABLE \"Folders\" ADD COLUMN \"IsPrivate\" INTEGER NOT NULL DEFAULT 0";
            await alter.ExecuteNonQueryAsync();
            exists = true;
            Console.Error.WriteLine("[STARTUP] Added Folders.IsPrivate (SQLite).");
        }
        if (exists)
        {
            using var stamp = cn.CreateCommand();
            stamp.CommandText =
                "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\",\"ProductVersion\") " +
                "SELECT $mid, '8.0.10' " +
                "WHERE EXISTS (SELECT 1 FROM sqlite_master WHERE type='table' AND name='__EFMigrationsHistory') " +
                "AND NOT EXISTS (SELECT 1 FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = $mid)";
            stamp.Parameters.AddWithValue("$mid", V184);
            var stamped = await stamp.ExecuteNonQueryAsync();
            if (stamped > 0) Console.Error.WriteLine("[STARTUP] Baseline-stamped V184 (SQLite).");
        }
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("[STARTUP] EnsureFolderIsPrivateColumnAsync failed: " + ex.Message);
    }
}

// v1.10.166: Rescue für Folders.Kind + ShareLinks.AllowUploads (V189). Beide
// NOT NULL DEFAULT 0, deshalb außerhalb von EnsureForensicColumnsAsync (die
// nur NULL-Spalten anhängt). Idempotent — legt die Spalte an falls sie fehlt,
// stempelt V189 in __EFMigrationsHistory sobald beide da sind. Analog zu
// EnsureFolderIsPrivateColumnAsync für den Fall dass MigrateAsync V189 nicht
// anwendet.
static async Task EnsureGalleryColumnsAsync(NimShareDbContext db)
{
    const string V189 = "20260725100000_V189_FolderGalleryMode";
    try
    {
        var connStr = db.Database.GetConnectionString();
        using var cn = new Microsoft.Data.Sqlite.SqliteConnection(connStr);
        await cn.OpenAsync();
        var kindExists = await ColHasSqliteAsync(cn, "Folders", "Kind");
        if (!kindExists)
        {
            using var alter = cn.CreateCommand();
            alter.CommandText = "ALTER TABLE \"Folders\" ADD COLUMN \"Kind\" INTEGER NOT NULL DEFAULT 0";
            await alter.ExecuteNonQueryAsync();
            kindExists = true;
            Console.Error.WriteLine("[STARTUP] Added Folders.Kind (SQLite).");
        }
        var allowExists = await ColHasSqliteAsync(cn, "ShareLinks", "AllowUploads");
        if (!allowExists)
        {
            using var alter = cn.CreateCommand();
            alter.CommandText = "ALTER TABLE \"ShareLinks\" ADD COLUMN \"AllowUploads\" INTEGER NOT NULL DEFAULT 0";
            await alter.ExecuteNonQueryAsync();
            allowExists = true;
            Console.Error.WriteLine("[STARTUP] Added ShareLinks.AllowUploads (SQLite).");
        }
        var dispExists = await ColHasSqliteAsync(cn, "ShareLinks", "DisplayAsGallery");
        if (!dispExists)
        {
            using var alter = cn.CreateCommand();
            alter.CommandText = "ALTER TABLE \"ShareLinks\" ADD COLUMN \"DisplayAsGallery\" INTEGER NOT NULL DEFAULT 0";
            await alter.ExecuteNonQueryAsync();
            dispExists = true;
            Console.Error.WriteLine("[STARTUP] Added ShareLinks.DisplayAsGallery (SQLite).");
        }
        if (kindExists && allowExists && dispExists)
        {
            using var stamp = cn.CreateCommand();
            stamp.CommandText =
                "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\",\"ProductVersion\") " +
                "SELECT $mid, '8.0.10' " +
                "WHERE EXISTS (SELECT 1 FROM sqlite_master WHERE type='table' AND name='__EFMigrationsHistory') " +
                "AND NOT EXISTS (SELECT 1 FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = $mid)";
            stamp.Parameters.AddWithValue("$mid", V189);
            var stamped = await stamp.ExecuteNonQueryAsync();
            if (stamped > 0) Console.Error.WriteLine("[STARTUP] Baseline-stamped V189 (SQLite).");
        }
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("[STARTUP] EnsureGalleryColumnsAsync failed: " + ex.Message);
    }
}

static async Task<bool> ColHasSqliteAsync(Microsoft.Data.Sqlite.SqliteConnection cn, string table, string col)
{
    using var cmd = cn.CreateCommand();
    cmd.CommandText = $"PRAGMA table_info(\"{table}\")";
    using var rdr = await cmd.ExecuteReaderAsync();
    while (await rdr.ReadAsync())
    {
        if (string.Equals(rdr.GetString(1), col, StringComparison.OrdinalIgnoreCase)) return true;
    }
    return false;
}

// v1.10.121: Legt die LinkEntries-Tabelle (Linksammlung, Migration V185) an,
// falls sie fehlt, und stempelt V185 in __EFMigrationsHistory. Nötig, weil auf
// Bestands-DBs der MigrateAsync-Loop an einem V184-Replay hängen bleiben und
// V185 dadurch nie ausführen konnte → „no such table: LinkEntries". CREATE
// TABLE IF NOT EXISTS ist idempotent; auf frischen DBs, die V185 regulär via
// MigrateAsync bekommen, ist die Tabelle bereits da und der Aufruf ein No-op.
static async Task EnsureLinkEntriesTableAsync(NimShareDbContext db)
{
    const string V185 = "20260722120000_V185_LinkEntries";
    try
    {
        var connStr = db.Database.GetConnectionString();
        using var cn = new Microsoft.Data.Sqlite.SqliteConnection(connStr);
        await cn.OpenAsync();
        using (var create = cn.CreateCommand())
        {
            create.CommandText =
                "CREATE TABLE IF NOT EXISTS \"LinkEntries\" (" +
                "\"Id\" TEXT NOT NULL CONSTRAINT \"PK_LinkEntries\" PRIMARY KEY, " +
                "\"Title\" TEXT NOT NULL, " +
                "\"Url\" TEXT NOT NULL, " +
                "\"Description\" TEXT NULL, " +
                "\"Emoji\" TEXT NULL, " +
                "\"SortOrder\" INTEGER NOT NULL, " +
                "\"CreatedByUserId\" TEXT NOT NULL, " +
                "\"CreatedAt\" INTEGER NOT NULL, " +
                "\"UpdatedAt\" INTEGER NOT NULL)";
            await create.ExecuteNonQueryAsync();
        }
        using (var idx = cn.CreateCommand())
        {
            idx.CommandText = "CREATE INDEX IF NOT EXISTS \"IX_LinkEntries_SortOrder\" ON \"LinkEntries\" (\"SortOrder\")";
            await idx.ExecuteNonQueryAsync();
        }
        using (var stamp = cn.CreateCommand())
        {
            stamp.CommandText =
                "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\",\"ProductVersion\") " +
                "SELECT $mid, '8.0.10' " +
                "WHERE EXISTS (SELECT 1 FROM sqlite_master WHERE type='table' AND name='__EFMigrationsHistory') " +
                "AND NOT EXISTS (SELECT 1 FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = $mid)";
            stamp.Parameters.AddWithValue("$mid", V185);
            var stamped = await stamp.ExecuteNonQueryAsync();
            if (stamped > 0) Console.Error.WriteLine("[STARTUP] Baseline-stamped V185 (SQLite).");
        }
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("[STARTUP] EnsureLinkEntriesTableAsync failed: " + ex.Message);
    }
}

// v1.10.161: Generischer Pre-Stamper. Iteriert die pending-Migrations und
// stempelt jede, deren Ziel-Objekte in der DB bereits existieren, direkt
// in __EFMigrationsHistory. Damit vermeidet MigrateAsync das „duplicate
// column"/„table already exists"-Muster, das V184/V185/V186 alle jeweils
// silent hat abbrechen lassen. Zwei erkannte Muster reichen für die
// bisherige NimShare-Migration-Historie:
//   (1) Migration erzeugt genau EINE Tabelle (+ optionale Indizes) —
//       Tabelle existiert schon in der DB → stempeln.
//   (2) Migration fügt nur Spalten hinzu — ALLE Ziel-Spalten existieren
//       schon → stempeln.
// Alles darüber hinaus (mehrere Tabellen, ForeignKey-Adds, Data-Seeds)
// wird nicht angerührt; MigrateAsync bekommt seine Chance wie bisher.
static async Task PreStampAlreadyAppliedMigrationsAsync(NimShareDbContext db)
{
    try
    {
        var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
        if (pending.Count == 0) return;

        // EF-Core-8-Service für die Migration-Metadaten. Weckt die
        // handwritten Migrations aus der MigrationsAssembly.
        var migAsm = db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrationsAssembly>();
        var activeProvider = db.Database.ProviderName ?? "";

        foreach (var migId in pending)
        {
            if (!migAsm.Migrations.TryGetValue(migId, out var migType)) continue;
            Microsoft.EntityFrameworkCore.Migrations.Migration migration;
            try { migration = migAsm.CreateMigration(migType, activeProvider); }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[STARTUP] PreStamp: konnte Migration {migId} nicht instanziieren: {ex.Message}");
                continue;
            }
            var ops = migration.UpOperations;

            // Muster 1: nur CreateTable + CreateIndex-Ops, ALLE Tabellen
            // existieren bereits. Deckt v1.10.161 auf V183 (BlockedUsers +
            // ContentReports gleichzeitig) — der Vorgänger-Regex "genau EINE
            // Tabelle" fiel dort noch durch und die Migration crashte an
            // "table BlockedUsers already exists".
            var creates = ops.OfType<Microsoft.EntityFrameworkCore.Migrations.Operations.CreateTableOperation>().ToList();
            bool onlyTableAndIndexes = ops.All(o =>
                o is Microsoft.EntityFrameworkCore.Migrations.Operations.CreateTableOperation
                || o is Microsoft.EntityFrameworkCore.Migrations.Operations.CreateIndexOperation);
            if (creates.Count >= 1 && onlyTableAndIndexes)
            {
                bool allTablesPresent = true;
                foreach (var ct in creates)
                {
                    if (!await TableExistsAsync(db, ct.Name)) { allTablesPresent = false; break; }
                }
                if (allTablesPresent)
                {
                    await StampMigrationAsync(db, migId);
                    var tableList = string.Join(", ", creates.Select(c => c.Name));
                    Console.Error.WriteLine($"[STARTUP] PreStamp: {migId} → Tabellen {tableList} existieren bereits, gestempelt.");
                    continue;
                }
            }

            // Muster 2: ausschließlich AddColumn-Ops, alle Ziel-Spalten
            // existieren schon.
            var addCols = ops.OfType<Microsoft.EntityFrameworkCore.Migrations.Operations.AddColumnOperation>().ToList();
            if (addCols.Count > 0 && ops.All(o => o is Microsoft.EntityFrameworkCore.Migrations.Operations.AddColumnOperation))
            {
                bool allPresent = true;
                foreach (var ac in addCols)
                {
                    if (!await ColumnExistsAsync(db, ac.Table, ac.Name)) { allPresent = false; break; }
                }
                if (allPresent)
                {
                    await StampMigrationAsync(db, migId);
                    Console.Error.WriteLine($"[STARTUP] PreStamp: {migId} → alle {addCols.Count} Spalten existieren bereits, gestempelt.");
                }
            }
        }
    }
    catch (Exception ex)
    {
        // PreStamp ist eine Optimierung, keine Voraussetzung — Fehler
        // dürfen nicht den Start blockieren. Migration-Loop läuft normal.
        Console.Error.WriteLine($"[STARTUP] PreStampAlreadyAppliedMigrationsAsync failed: {ex.Message}");
    }
}

static async Task<bool> TableExistsAsync(NimShareDbContext db, string table)
{
    var conn = db.Database.GetConnectionString();
    using var cn = new Microsoft.Data.Sqlite.SqliteConnection(conn);
    await cn.OpenAsync();
    using var cmd = cn.CreateCommand();
    cmd.CommandText = "SELECT COUNT(1) FROM sqlite_master WHERE type='table' AND name=$t";
    cmd.Parameters.AddWithValue("$t", table);
    return Convert.ToInt32(await cmd.ExecuteScalarAsync() ?? 0) > 0;
}

static async Task<bool> ColumnExistsAsync(NimShareDbContext db, string table, string column)
{
    var conn = db.Database.GetConnectionString();
    using var cn = new Microsoft.Data.Sqlite.SqliteConnection(conn);
    await cn.OpenAsync();
    using var cmd = cn.CreateCommand();
    cmd.CommandText = $"PRAGMA table_info(\"{table.Replace("\"", "\"\"")}\")";
    using var rdr = await cmd.ExecuteReaderAsync();
    while (await rdr.ReadAsync())
    {
        if (string.Equals(rdr.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return true;
    }
    return false;
}

// v1.12.24: Die Migrationen InitialCreate … V176 liegen in NimShare.Api,
// die MigrationsAssembly ist aber NimShare.Core (V177+). Auf einer leeren
// DB lief MigrateAsync deshalb ab V177 gegen nicht vorhandene Tabellen
// ("no such table: Folders") — eine Neuinstallation (Deploy-to-Azure,
// lokale Entwicklung) konnte nie starten. Für den Fall "DB hat noch gar
// keine Tabellen" legen wir das aktuelle Schema aus dem Modell an und
// stempeln jede bekannte Migration, damit künftige Migrationen normal
// laufen. Sobald irgendeine Tabelle existiert, tut die Methode nichts.
static async Task BootstrapFreshSqliteDatabaseAsync(NimShareDbContext db)
{
    var conn = db.Database.GetConnectionString();
    await using (var cn = new Microsoft.Data.Sqlite.SqliteConnection(conn))
    {
        await cn.OpenAsync();
        await using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(1) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'";
        if (Convert.ToInt32(await cmd.ExecuteScalarAsync() ?? 0) > 0) return;
    }

    var creator = db.GetService<Microsoft.EntityFrameworkCore.Storage.IRelationalDatabaseCreator>();
    await creator.CreateTablesAsync();

    var history = db.GetService<Microsoft.EntityFrameworkCore.Migrations.IHistoryRepository>();
    await db.Database.ExecuteSqlRawAsync(history.GetCreateIfNotExistsScript());

    var migAsm = db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrationsAssembly>();
    foreach (var migId in migAsm.Migrations.Keys)
        await StampMigrationAsync(db, migId);

    Console.Error.WriteLine($"[STARTUP] Neue leere Datenbank: Schema aus dem Modell angelegt, {migAsm.Migrations.Count} Migrationen gestempelt.");
}

// v1.12.25: Brücke vom alten Migrationsstand (V177–V211, auf zwei Projekte
// verteilt, veralteter Snapshot) zur gebündelten Basis V212_Baseline.
// Neue, leere DBs bekommen das Schema über BootstrapFreshSqliteDatabaseAsync
// bzw. die Basis-Migration selbst. Bestehende DBs (Produktion) haben das
// Schema bereits; dort wird die Basis nur in die History eingetragen.
// Vorher wird jede Tabelle und Spalte des Modells gegen die DB geprüft;
// Abweichungen landen sichtbar in StartupState (/diagnostics, Admin-Banner).
static async Task StampBaselineOverExistingSchemaAsync(NimShareDbContext db)
{
    var baselineId = db.Database.GetMigrations().FirstOrDefault(m => m.EndsWith("_V212_Baseline", StringComparison.Ordinal));
    if (baselineId is null) return;
    var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
    if (!pending.Contains(baselineId)) return;
    if (!await TableExistsAsync(db, "Users")) return; // leere DB → Migrate legt alles an

    var missingTables = new List<string>();
    var missingColumns = new List<string>();
    foreach (var table in db.Model.GetRelationalModel().Tables)
    {
        if (!await TableExistsAsync(db, table.Name)) { missingTables.Add(table.Name); continue; }
        foreach (var col in table.Columns)
        {
            if (!await ColumnExistsAsync(db, table.Name, col.Name)) missingColumns.Add($"{table.Name}.{col.Name}");
        }
    }
    if (missingTables.Count > 0)
    {
        var msg = $"Baseline nicht gestempelt — Tabellen fehlen: {string.Join(", ", missingTables)}. Diese Datenbank ist älter als v1.12.24; bitte zuerst v1.12.24 einspielen.";
        Console.Error.WriteLine("[STARTUP] " + msg);
        NimShare.Api.Controllers.StartupState.Add(msg);
        return;
    }
    if (missingColumns.Count > 0)
    {
        var msg = $"Schema weicht vom Modell ab, fehlende Spalten: {string.Join(", ", missingColumns)}";
        Console.Error.WriteLine("[STARTUP] ⚠ " + msg);
        NimShare.Api.Controllers.StartupState.Add(msg);
    }
    await StampMigrationAsync(db, baselineId);
    Console.Error.WriteLine($"[STARTUP] Bestehendes Schema geprüft, {baselineId} gestempelt (nicht ausgeführt).");
}

static async Task StampMigrationAsync(NimShareDbContext db, string migId)
{
    var conn = db.Database.GetConnectionString();
    using var cn = new Microsoft.Data.Sqlite.SqliteConnection(conn);
    await cn.OpenAsync();
    using var cmd = cn.CreateCommand();
    cmd.CommandText =
        "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\",\"ProductVersion\") " +
        "SELECT $mid, '8.0.10' " +
        "WHERE EXISTS (SELECT 1 FROM sqlite_master WHERE type='table' AND name='__EFMigrationsHistory') " +
        "AND NOT EXISTS (SELECT 1 FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = $mid)";
    cmd.Parameters.AddWithValue("$mid", migId);
    await cmd.ExecuteNonQueryAsync();
}

// v1.10.155: Legt die InstanceCas-Tabelle an (Instance-Root-CA, Migration
// V186), falls sie fehlt, und stempelt V186 in __EFMigrationsHistory —
// analog zu EnsureLinkEntriesTableAsync (V185). Rescue-Pfad für Bestands-
// DBs, die den v1.10.153-Deploy erlebt haben, aber V186 nicht angewandt
// bekommen haben (der wahrscheinlichste Grund: silent MigrateAsync-Abbruch
// nach einem früheren Migration-Retry).
static async Task EnsureInstanceCasTableAsync(NimShareDbContext db)
{
    const string V186 = "20260724100000_V186_InstanceCa";
    try
    {
        var connStr = db.Database.GetConnectionString();
        using var cn = new Microsoft.Data.Sqlite.SqliteConnection(connStr);
        await cn.OpenAsync();
        using (var create = cn.CreateCommand())
        {
            create.CommandText =
                "CREATE TABLE IF NOT EXISTS \"InstanceCas\" (" +
                "\"Id\" TEXT NOT NULL CONSTRAINT \"PK_InstanceCas\" PRIMARY KEY, " +
                "\"Name\" TEXT NOT NULL, " +
                "\"SubjectDn\" TEXT NOT NULL, " +
                "\"NotBefore\" INTEGER NOT NULL, " +
                "\"NotAfter\" INTEGER NOT NULL, " +
                "\"Thumbprint\" TEXT NOT NULL, " +
                "\"PfxDataEncrypted\" BLOB NOT NULL, " +
                "\"IsActive\" INTEGER NOT NULL, " +
                "\"CreatedAt\" INTEGER NOT NULL)";
            await create.ExecuteNonQueryAsync();
        }
        using (var idx = cn.CreateCommand())
        {
            idx.CommandText = "CREATE INDEX IF NOT EXISTS \"IX_InstanceCas_IsActive_NotAfter\" ON \"InstanceCas\" (\"IsActive\", \"NotAfter\")";
            await idx.ExecuteNonQueryAsync();
        }
        using (var stamp = cn.CreateCommand())
        {
            stamp.CommandText =
                "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\",\"ProductVersion\") " +
                "SELECT $mid, '8.0.10' " +
                "WHERE EXISTS (SELECT 1 FROM sqlite_master WHERE type='table' AND name='__EFMigrationsHistory') " +
                "AND NOT EXISTS (SELECT 1 FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = $mid)";
            stamp.Parameters.AddWithValue("$mid", V186);
            var stamped = await stamp.ExecuteNonQueryAsync();
            if (stamped > 0) Console.Error.WriteLine("[STARTUP] Baseline-stamped V186 (SQLite).");
        }
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("[STARTUP] EnsureInstanceCasTableAsync failed: " + ex.Message);
    }
}

// v1.10.48: Sortiert Legacy-Duplikate von Scope-Root-Ordnern in einen
// einzigen offiziellen Root pro (Scope, OwnerUserId, OwnerGroupId). Der
// älteste Ordner (per CreatedAt / dann Id) gewinnt. Alle jüngeren Roots
// werden zu Kindern des offiziellen Roots. Speichert nur wenn was
// verschoben wurde.
static async Task RepairDuplicateFolderRootsAsync(NimShareDbContext db)
{
    var allRoots = await db.Folders
        .Where(f => f.ParentFolderId == null)
        .ToListAsync();
    // Gruppierung nach dem "logischen Owner": Scope + OwnerUserId + OwnerGroupId.
    // Personal/Group haben Owner, Public hat beide null.
    var groups = allRoots.GroupBy(f => (f.Scope, f.OwnerUserId, f.OwnerGroupId)).ToList();
    int moved = 0;
    foreach (var g in groups)
    {
        if (g.Count() <= 1) continue;
        var ordered = g.OrderBy(f => f.CreatedAt).ThenBy(f => f.Id).ToList();
        var official = ordered[0];
        for (int i = 1; i < ordered.Count; i++)
        {
            var dup = ordered[i];
            dup.ParentFolderId = official.Id;
            moved++;
        }
    }
    if (moved > 0)
    {
        await db.SaveChangesAsync();
        Console.Error.WriteLine($"[STARTUP] Re-parented {moved} legacy duplicate root folder(s) under their official scope-root.");
    }
}

/// <summary>
/// Idempotently re-adds columns that v1.9.1's V179 dropped on the Sqlite
/// side. Runs BEFORE MigrateAsync so the migrator can proceed against a
/// well-formed schema. Each expected column is probed via
/// <c>PRAGMA table_info</c>; only missing ones get an ALTER TABLE ADD
/// COLUMN. Runs on every startup — cheap, safe, and self-heals any Sqlite
/// DB corrupted by the v1.9.1 deploy.
/// </summary>
static async Task RepairSqliteMissingColumnsAsync(NimShareDbContext db, IServiceProvider services)
{
    // First: ensure any post-baseline tables exist. BaselineSqliteIfNeededAsync
    // stamps every known migration as applied, so MigrateAsync would skip
    // CREATE TABLE ops for anything the baseline covered — this catches
    // instances that jumped past the release that introduced a new table.
    // Add here every table introduced by a migration that might have been
    // missed on old-DB installs (pre-v1.10.1 wrong-MigrationsAssembly window).
    var expectedTables = new (string Name, string CreateSql)[]
    {
        // V178 — SigningCertificates (signature workflow, cert management).
        // On instances that installed before v1.7.x AND never ran the
        // migration due to the MigrationsAssembly bug, this table simply
        // didn't exist — cert-generation crashed with "no such table".
        ("SigningCertificates", @"CREATE TABLE IF NOT EXISTS SigningCertificates (
            Id TEXT NOT NULL PRIMARY KEY,
            OwnerUserId TEXT NOT NULL,
            Name TEXT NOT NULL,
            SubjectCommonName TEXT NOT NULL,
            Issuer TEXT NOT NULL,
            NotBefore INTEGER NOT NULL,
            NotAfter INTEGER NOT NULL,
            Thumbprint TEXT NOT NULL,
            IsSelfIssued INTEGER NOT NULL,
            PfxDataEncrypted BLOB NOT NULL,
            IsDefault INTEGER NOT NULL,
            CreatedAt INTEGER NOT NULL,
            LastUsedAt INTEGER NULL,
            UseCount INTEGER NOT NULL,
            FOREIGN KEY (OwnerUserId) REFERENCES Users(Id) ON DELETE CASCADE
        )"),
        // V181 — FilePins. Idempotent CREATE TABLE IF NOT EXISTS matches the
        // migration column-for-column (Sqlite types). Indexes below.
        ("FilePins", @"CREATE TABLE IF NOT EXISTS FilePins (
            Id TEXT NOT NULL PRIMARY KEY,
            UserId TEXT NOT NULL,
            FileId TEXT NOT NULL,
            Note TEXT NULL,
            PinnedAt INTEGER NOT NULL,
            FOREIGN KEY (UserId) REFERENCES Users(Id) ON DELETE CASCADE,
            FOREIGN KEY (FileId) REFERENCES Files(Id) ON DELETE CASCADE
        )"),
        // v1.10.82: UGC-Moderation — analog zum V181-Muster: idempotente
        // CREATE-Statements matchen V183 exakt, damit baseline-stamped
        // Instanzen ohne Explicit-Migrate ebenfalls die Tabellen bekommen.
        ("BlockedUsers", @"CREATE TABLE IF NOT EXISTS BlockedUsers (
            Id TEXT NOT NULL PRIMARY KEY,
            UserId TEXT NOT NULL,
            BlockedUserId TEXT NOT NULL,
            CreatedAt INTEGER NOT NULL,
            Reason TEXT NULL,
            FOREIGN KEY (UserId) REFERENCES Users(Id) ON DELETE CASCADE,
            FOREIGN KEY (BlockedUserId) REFERENCES Users(Id) ON DELETE CASCADE
        )"),
        ("ContentReports", @"CREATE TABLE IF NOT EXISTS ContentReports (
            Id TEXT NOT NULL PRIMARY KEY,
            ReporterUserId TEXT NOT NULL,
            SubjectKind INTEGER NOT NULL,
            SubjectId TEXT NOT NULL,
            SubjectLabel TEXT NULL,
            SubjectOwnerUserId TEXT NULL,
            Reason INTEGER NOT NULL,
            Note TEXT NULL,
            CreatedAt INTEGER NOT NULL,
            Status INTEGER NOT NULL,
            ResolvedAt INTEGER NULL,
            ResolvedByUserId TEXT NULL,
            Resolution INTEGER NULL,
            ResolutionNote TEXT NULL,
            FOREIGN KEY (ReporterUserId) REFERENCES Users(Id) ON DELETE CASCADE,
            FOREIGN KEY (ResolvedByUserId) REFERENCES Users(Id) ON DELETE SET NULL
        )"),
    };
    try
    {
        var conn0 = db.Database.GetDbConnection();
        await conn0.OpenAsync();
        foreach (var (name, sql) in expectedTables)
        {
            await using var cmd = conn0.CreateCommand();
            cmd.CommandText = sql;
            await cmd.ExecuteNonQueryAsync();
        }
        // Indexes are separate statements so a missing table above doesn't
        // dropkick the whole batch.
        await using (var cmd = conn0.CreateCommand())
        {
            cmd.CommandText = "CREATE UNIQUE INDEX IF NOT EXISTS IX_FilePins_UserId_FileId ON FilePins(UserId, FileId)";
            await cmd.ExecuteNonQueryAsync();
        }
        await using (var cmd = conn0.CreateCommand())
        {
            cmd.CommandText = "CREATE INDEX IF NOT EXISTS IX_FilePins_UserId_PinnedAt ON FilePins(UserId, PinnedAt)";
            await cmd.ExecuteNonQueryAsync();
        }
        // Cascade-delete perf: matches migration V181 which creates this
        // non-unique FK index. Missing it caused a full FilePins scan for
        // every StorageFile delete.
        await using (var cmd = conn0.CreateCommand())
        {
            cmd.CommandText = "CREATE INDEX IF NOT EXISTS IX_FilePins_FileId ON FilePins(FileId)";
            await cmd.ExecuteNonQueryAsync();
        }
        // SigningCertificates indexes (v1.10.14 fix): match V178 exactly.
        await using (var cmd = conn0.CreateCommand())
        {
            cmd.CommandText = "CREATE INDEX IF NOT EXISTS IX_SigningCertificates_OwnerUserId_NotAfter ON SigningCertificates(OwnerUserId, NotAfter)";
            await cmd.ExecuteNonQueryAsync();
        }
        await using (var cmd = conn0.CreateCommand())
        {
            cmd.CommandText = "CREATE UNIQUE INDEX IF NOT EXISTS IX_SigningCertificates_OwnerUserId_Thumbprint ON SigningCertificates(OwnerUserId, Thumbprint)";
            await cmd.ExecuteNonQueryAsync();
        }
        // v1.10.82: UGC-Moderation indexes (matches V183)
        await using (var cmd = conn0.CreateCommand())
        {
            cmd.CommandText = "CREATE UNIQUE INDEX IF NOT EXISTS IX_BlockedUsers_UserId_BlockedUserId ON BlockedUsers(UserId, BlockedUserId)";
            await cmd.ExecuteNonQueryAsync();
        }
        await using (var cmd = conn0.CreateCommand())
        {
            cmd.CommandText = "CREATE INDEX IF NOT EXISTS IX_BlockedUsers_BlockedUserId ON BlockedUsers(BlockedUserId)";
            await cmd.ExecuteNonQueryAsync();
        }
        await using (var cmd = conn0.CreateCommand())
        {
            cmd.CommandText = "CREATE INDEX IF NOT EXISTS IX_ContentReports_Status_CreatedAt ON ContentReports(Status, CreatedAt)";
            await cmd.ExecuteNonQueryAsync();
        }
        await using (var cmd = conn0.CreateCommand())
        {
            cmd.CommandText = "CREATE INDEX IF NOT EXISTS IX_ContentReports_SubjectKind_SubjectId ON ContentReports(SubjectKind, SubjectId)";
            await cmd.ExecuteNonQueryAsync();
        }
        await using (var cmd = conn0.CreateCommand())
        {
            cmd.CommandText = "CREATE INDEX IF NOT EXISTS IX_ContentReports_ReporterUserId ON ContentReports(ReporterUserId)";
            await cmd.ExecuteNonQueryAsync();
        }
        await using (var cmd = conn0.CreateCommand())
        {
            cmd.CommandText = "CREATE INDEX IF NOT EXISTS IX_ContentReports_ResolvedByUserId ON ContentReports(ResolvedByUserId)";
            await cmd.ExecuteNonQueryAsync();
        }
        // If Repair just brought FilePins / SigningCertificates into existence
        // on an instance that was baseline-stamped BEFORE these migrations
        // (history has rows but no V178/V181 row), MigrateAsync would try to
        // re-run their CREATE TABLE and crash on "table already exists".
        // Stamp them as applied so history and schema agree.
        var stampNames = new[]
        {
            "20260719145800_V178_SigningCertificates",
            "20260720055248_V181_FilePins",
        };
        foreach (var mid in stampNames)
        {
            await using var cmd = conn0.CreateCommand();
            cmd.CommandText = @"INSERT OR IGNORE INTO __EFMigrationsHistory (MigrationId, ProductVersion)
                                SELECT $mid, '8.0.0'
                                WHERE EXISTS (SELECT 1 FROM sqlite_master WHERE type='table' AND name='__EFMigrationsHistory')
                                  AND EXISTS (SELECT 1 FROM __EFMigrationsHistory);";
            var p = cmd.CreateParameter(); p.ParameterName = "$mid"; p.Value = mid; cmd.Parameters.Add(p);
            await cmd.ExecuteNonQueryAsync();
        }
        // Diagnostic: list any table from the EF model that's STILL missing
        // after repair. If Marcus sees something else 500 with "no such
        // table", this log tells us exactly what to add here next.
        try
        {
            var expectedFromModel = db.Model.GetEntityTypes()
                .Select(e => e.GetTableName())
                .Where(n => !string.IsNullOrEmpty(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var cmd = conn0.CreateCommand())
            {
                cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
                await using var rd = await cmd.ExecuteReaderAsync();
                while (await rd.ReadAsync()) existing.Add(rd.GetString(0));
            }
            var missing = expectedFromModel.Where(n => n is not null && !existing.Contains(n!)).ToList();
            if (missing.Count > 0)
            {
                services.GetService<ILoggerFactory>()?.CreateLogger("Startup")
                    ?.LogWarning("Sqlite schema drift: tables in EF model but missing from DB: {Missing}. Add to RepairSqliteMissingColumnsAsync.expectedTables.",
                        string.Join(", ", missing));
            }
        }
        catch { /* diagnostic only */ }
    }
    catch (Exception ex) { Console.Error.WriteLine("[STARTUP] Table repair failed: " + ex.Message); }

    // (table, column, type-and-constraints) tuples for anything V179 might
    // have dropped. Keep this list narrow — repairs are a last-resort
    // safety net, not a substitute for real migrations.
    var expected = new (string Table, string Column, string DdlType)[]
    {
        ("Folders", "Color", "TEXT"),
        ("Folders", "Emoji", "TEXT"),
        // V180 — never applied on instances that ran with the wrong
        // MigrationsAssembly. NOT NULL DEFAULT 0 matches the migration.
        ("Users", "ShowAvatarOnLandings", "INTEGER NOT NULL DEFAULT 0"),
        // V181 — belt-and-braces; MigrateAsync now handles new migrations
        // correctly, but this catches instances that upgrade past a broken
        // window. Note: adding a column, NOT the whole FilePins table (that
        // MigrateAsync WILL create fresh since it's un-stamped in baseline).
    };
    try
    {
        var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();
        foreach (var (table, column, ddlType) in expected)
        {
            bool tableExists;
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT COUNT(1) FROM sqlite_master WHERE type='table' AND name=$t";
                var p = cmd.CreateParameter(); p.ParameterName = "$t"; p.Value = table; cmd.Parameters.Add(p);
                tableExists = Convert.ToInt32(await cmd.ExecuteScalarAsync() ?? 0) > 0;
            }
            if (!tableExists) continue;
            bool columnExists;
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = $"SELECT COUNT(1) FROM pragma_table_info('{table}') WHERE name=$c";
                var p = cmd.CreateParameter(); p.ParameterName = "$c"; p.Value = column; cmd.Parameters.Add(p);
                columnExists = Convert.ToInt32(await cmd.ExecuteScalarAsync() ?? 0) > 0;
            }
            if (columnExists) continue;
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {ddlType}";
                await cmd.ExecuteNonQueryAsync();
            }
            services.GetService<ILoggerFactory>()?.CreateLogger("Startup")
                ?.LogWarning("Restored missing Sqlite column {Table}.{Column} (dropped by v1.9.1 V179 bug).",
                    table, column);
        }
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("[STARTUP] Sqlite column repair failed: " + ex.Message);
        // Non-fatal — MigrateAsync will surface any real damage.
    }
}

/// <summary>
/// On any instance where the Users table exists but <c>__EFMigrationsHistory</c> is empty
/// (the case for every deployed DB from v1.7 through v1.10.0, because
/// MigrationsAssembly pointed at NimShare.Api which contained ZERO Migration
/// subclasses), stamp every migration currently known to the model as
/// applied. Then MigrateAsync becomes a no-op for the current release and
/// only future migrations added after this point actually run.
///
/// Combined with RepairSqliteMissingColumnsAsync (which ensures the schema
/// really matches), this is safe: the DB and history agree.
/// </summary>
static async Task BaselineSqliteIfNeededAsync(NimShareDbContext db, IServiceProvider services)
{
    try
    {
        var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();
        bool usersExists;
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(1) FROM sqlite_master WHERE type='table' AND name='Users'";
            usersExists = Convert.ToInt32(await cmd.ExecuteScalarAsync() ?? 0) > 0;
        }
        if (!usersExists) return; // fresh DB — MigrateAsync will create everything cleanly
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"CREATE TABLE IF NOT EXISTS __EFMigrationsHistory (
                MigrationId TEXT NOT NULL PRIMARY KEY,
                ProductVersion TEXT NOT NULL)";
            await cmd.ExecuteNonQueryAsync();
        }
        long historyRows;
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(1) FROM __EFMigrationsHistory";
            historyRows = Convert.ToInt64(await cmd.ExecuteScalarAsync() ?? 0);
        }
        if (historyRows > 0) return; // already stamped or partly migrated — leave alone
        var toStamp = db.Database.GetMigrations().ToList();
        foreach (var m in toStamp)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ($id, $v)";
            var p1 = cmd.CreateParameter(); p1.ParameterName = "$id"; p1.Value = m; cmd.Parameters.Add(p1);
            var p2 = cmd.CreateParameter(); p2.ParameterName = "$v"; p2.Value = "8.0.10"; cmd.Parameters.Add(p2);
            await cmd.ExecuteNonQueryAsync();
        }
        services.GetService<ILoggerFactory>()?.CreateLogger("Startup")
            ?.LogWarning("Baseline-stamped {Count} Sqlite migrations. The MigrationsAssembly config used to point at the wrong assembly, so nothing was ever recorded; RepairSqliteMissingColumnsAsync already brought the schema in line with the model.",
                toStamp.Count);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("[STARTUP] Sqlite baseline-stamp failed: " + ex.Message);
    }
}

public partial class Program { }
