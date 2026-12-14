using System.Globalization;
using ImageMagick;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NimShare.Api.Services;
using NimShare.Core.Data;
using NimShare.Core.Entities;

namespace NimShare.Api.Controllers;

/// <summary>
/// Public/anonymous AI endpoints used by the share landing and by the
/// authenticated share modal to draft cover emails.
/// </summary>
[Route("api/v1/ai")]
public class AiController : ControllerBase
{
    private readonly NimShareDbContext _db;
    private readonly IAiGatewayService _ai;
    private readonly IBlobStorageService _blobs;
    private readonly IGeoIpService _geo;

    public AiController(NimShareDbContext db, IAiGatewayService ai, IBlobStorageService blobs, IGeoIpService geo)
    {
        _db = db;
        _ai = ai;
        _blobs = blobs;
        _geo = geo;
    }

    /// <summary>v1.11.17: liefert (lat, lon) — bevorzugt die vom Client
    /// übergebenen Koordinaten (präziser, kommt vom Browser-GPS falls der
    /// Nutzer das erlaubt hat), sonst IP-basiert via GeoIpService (stadt-
    /// genau, kein Permission-Prompt nötig). Ersetzt die Pflicht, bei jedem
    /// Dashboard-Besuch die native Standort-Abfrage zu zeigen.</summary>
    private async Task<(double? Lat, double? Lon)> ResolveCoordinatesAsync(double? lat, double? lon, CancellationToken ct)
    {
        if (lat is double la && lon is double lo && Math.Abs(la) <= 90 && Math.Abs(lo) <= 180)
            return (la, lo);
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var (_, _, _, ipLat, ipLon) = await _geo.LookupFullAsync(ip, ct);
        return (ipLat, ipLon);
    }

    /// <summary>
    /// Pick the response language for AI calls. Uses CurrentUICulture, which
    /// the RequestLocalization middleware already populated from (in this
    /// order): explicit ?ui-culture= override, the .AspNetCore.Culture cookie
    /// set by the language picker, Accept-Language header from the browser,
    /// and finally the DefaultRequestCulture ("en"). "iv" (invariant, seen on
    /// some background threads) collapses to "en" so we never send an empty
    /// or malformed ISO code to the provider.
    /// </summary>
    private static string CurrentLanguageIso()
    {
        var code = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        if (string.IsNullOrEmpty(code) || code == "iv") return "en";
        return code;
    }

    // ── v1.10.114: KI-Startseiten-Begrüssung ────────────────────────────────
    // v1.10.128: Anrede (salutation) und Nachricht (body) getrennt, damit der
    // Client sie ordentlich formatieren kann (Zeile 1 „Guten Morgen, Marcus,",
    // darunter die Nachricht). `greeting` bleibt als voller Text erhalten
    // (Web-Rückwärtskompatibilität).
    public record GreetingResponse(string Greeting, string Salutation, string Body);

    /// <summary>
    /// Kurze, freundlich-lustige Begrüssung für die App-Startseite. Nutzt
    /// Name + Tageszeit; bei übergebenem lat/lon zusätzlich das aktuelle
    /// Wetter (Open-Meteo, kein API-Key). Fällt auf eine statische Begrüssung
    /// zurück, wenn kein AI-Provider konfiguriert ist.
    /// </summary>
    [Authorize(Policy = "ApiUser")]
    [HttpGet("greeting")]
    public async Task<IActionResult> Greeting(double? lat, double? lon,
        [FromServices] ICurrentUserService users,
        [FromServices] IHttpClientFactory httpFactory,
        [FromServices] ITimeService time,
        CancellationToken ct)
    {
        var me = await users.GetOrProvisionAsync(User, ct);
        // v1.10.165: Apple-5.1.1(i) — Server-Enforcement, damit ein modifizierter
        // Client oder curl den iOS-Consent-Dialog nicht umgehen kann.
        if (AiConsentGuard.RequireOrReject(this, me) is IActionResult noConsent) return noConsent;
        var firstName = (me.DisplayName ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? me.DisplayName ?? "";
        var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, time.DisplayZone);
        var hour = now.Hour;
        var daypart = hour < 5 ? "mitten in der Nacht"
            : hour < 11 ? "am Morgen"
            : hour < 14 ? "zur Mittagszeit"
            : hour < 18 ? "am Nachmittag"
            : hour < 22 ? "am Abend"
            : "spät abends";

        // Optionales Wetter via Open-Meteo (frei, ohne Key). Koordinaten:
        // Browser-GPS falls vom Client mitgeschickt, sonst IP-basiert
        // (v1.11.17 — kein Standort-Permission-Prompt mehr nötig).
        string? weather = null;
        var (resolvedLat, resolvedLon) = await ResolveCoordinatesAsync(lat, lon, ct);
        if (resolvedLat is double la && resolvedLon is double lo)
        {
            try
            {
                var http = httpFactory.CreateClient();
                http.Timeout = TimeSpan.FromSeconds(4);
                var url = $"https://api.open-meteo.com/v1/forecast?latitude={la.ToString(CultureInfo.InvariantCulture)}&longitude={lo.ToString(CultureInfo.InvariantCulture)}&current=temperature_2m,weather_code";
                using var resp = await http.GetAsync(url, ct);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                    var cur = doc.RootElement.GetProperty("current");
                    var temp = cur.GetProperty("temperature_2m").GetDouble();
                    var code = cur.GetProperty("weather_code").GetInt32();
                    weather = $"{Math.Round(temp)}°C, {WeatherCodeToText(code)}";
                }
            }
            catch { /* Wetter ist optional — Begrüssung geht auch ohne */ }
        }

        // v1.10.117: optionaler Cloud-Status von einer konfigurierten
        // Status-Seite (z. B. incident.io). Server-seitig holen, auf reinen
        // Text reduzieren, die KI baut ihn locker ein.
        string? statusText = null;
        var settings = await _ai.LoadAsync(ct);
        if (!string.IsNullOrWhiteSpace(settings.StatusPageUrl))
        {
            statusText = await FetchStatusSummaryAsync(settings.StatusPageUrl!, httpFactory, ct);
        }

        // v1.10.128: Anrede serverseitig bauen (Zeile 1), die KI liefert nur
        // noch die Nachricht darunter — so kann der Client sauber formatieren.
        // v1.10.137: Anrede in der Nutzersprache statt hart Deutsch.
        var lang = CurrentLanguageIso();
        var hiWord = SalutationWord(lang, hour);
        var salutation = string.IsNullOrEmpty(firstName) ? $"{hiWord}," : $"{hiWord}, {firstName},";

        var provider = await _ai.CreateProviderAsync(ct);
        var prompt =
            "Schreibe eine kurze, warme und WITZIGE Nachricht (1–2 Sätze) für die Startseite " +
            "einer Datei-Sharing-App. Sei richtig humorvoll: ein kleiner Wortwitz, eine " +
            "augenzwinkernde Bemerkung oder ein charmant-frecher Spruch sind ausdrücklich erwünscht — " +
            "gern auch mal ein Kalauer, solange es sympathisch und nicht albern wirkt. Nie platt, nie " +
            "beleidigend, kein Fachjargon. " +
            "WICHTIG: KEINE Anrede und KEINEN Namen — die Begrüssung wird separat " +
            "vorangestellt. Beginne direkt mit der Nachricht. " +
            $"Es ist gerade {daypart} — bau die Tageszeit ruhig pointiert mit ein. " +
            (weather is not null ? $"Das Wetter am Standort ist {weather} — beziehe es locker mit ein. " : "") +
            (statusText is not null
                ? $"Aktueller Cloud-Status (aus einer Status-Seite): »{statusText}«. "
                  + (string.IsNullOrWhiteSpace(settings.StatusPageProducts)
                        ? ""
                        : $"Berücksichtige dabei AUSSCHLIESSLICH diese Produkte: {settings.StatusPageProducts}. Alle anderen Dienste auf der Seite ignorieren. ")
                  + "Fasse den Status der relevanten Produkte in EINEM lockeren Satz zusammen — alles grün → kurz beruhigend erwähnen; gibt es eine Störung, nenne die betroffenen Produkte knapp und sachlich (kein Alarm). "
                : "") +
            "Kein Emoji-Overkill (höchstens eins), keine Anführungszeichen. " +
            $"Antworte in der Sprache mit ISO-Code '{lang}'. Nur die Nachricht, sonst nichts.";

        string body;
        try
        {
            var ai = await provider.FreeformAsync(prompt, lang, ct);
            body = string.IsNullOrWhiteSpace(ai) ? FallbackBody(lang) : ai.Trim().Trim('"');
        }
        catch { body = FallbackBody(lang); }

        var greeting = $"{salutation} {body}";
        return Ok(new GreetingResponse(greeting, salutation, body));
    }

    // v1.10.137: Anrede-Wort nach Tageszeit UND Sprache. Fällt auf Englisch
    // zurück, wenn die Sprache nicht in den unterstützten 6 ist.
    private static string SalutationWord(string lang, int hour)
    {
        var slot = hour < 11 ? 0 : hour < 18 ? 1 : 2;   // Morgen / Tag / Abend
        return (lang, slot) switch
        {
            ("de", 0) => "Guten Morgen", ("de", 1) => "Hallo",      ("de", _) => "Guten Abend",
            ("fr", 0) => "Bonjour",      ("fr", 1) => "Bonjour",    ("fr", _) => "Bonsoir",
            ("it", 0) => "Buongiorno",   ("it", 1) => "Ciao",       ("it", _) => "Buonasera",
            ("es", 0) => "Buenos días",  ("es", 1) => "Hola",       ("es", _) => "Buenas tardes",
            ("nl", 0) => "Goedemorgen",  ("nl", 1) => "Hallo",      ("nl", _) => "Goedenavond",
            (_,    0) => "Good morning",  (_,   1) => "Hello",       (_,    _) => "Good evening",
        };
    }

    // v1.10.137: Fallback-Nachricht in der Nutzersprache (wenn die KI nichts
    // liefert / kein Provider konfiguriert ist).
    private static string FallbackBody(string lang) => lang switch
    {
        "de" => "schön, dass du da bist.",
        "fr" => "ravi de vous revoir.",
        "it" => "bello rivederti.",
        "es" => "qué bueno verte.",
        "nl" => "fijn dat je er bent.",
        _    => "nice to see you.",
    };

    // ── v1.10.122: Wetter-Symbol + heutige Vorhersage ───────────────────────
    public record WeatherResponse(
        int TempC, int HighC, int LowC, int Code,
        string Text, string Emoji, string SfSymbol);

    /// <summary>
    /// Kompaktes, strukturiertes Wetter für ein Symbol in der App: aktuelle
    /// Temperatur + heutiges Hoch/Tief + ein Wetter-Code, den der Client als
    /// Emoji (Web) oder SF-Symbol (iOS) rendert. Open-Meteo, kein API-Key.
    /// Getrennt vom /greeting-Text, damit iOS ein eigenständiges Nav-Symbol
    /// und Web einen Chip neben der Begrüssung anzeigen kann.
    /// </summary>
    [Authorize(Policy = "ApiUser")]
    [HttpGet("weather")]
    public async Task<IActionResult> Weather(double? lat, double? lon,
        [FromServices] IHttpClientFactory httpFactory, CancellationToken ct)
    {
        // v1.11.17: IP-Fallback statt Pflicht-Browser-GPS — siehe
        // ResolveCoordinatesAsync.
        var (resolvedLat, resolvedLon) = await ResolveCoordinatesAsync(lat, lon, ct);
        if (resolvedLat is not double la || resolvedLon is not double lo)
            return Problem(statusCode: 503, title: "Location unavailable.",
                detail: "Neither client coordinates nor an IP-based location could be resolved.");
        try
        {
            var http = httpFactory.CreateClient();
            http.Timeout = TimeSpan.FromSeconds(4);
            var url = $"https://api.open-meteo.com/v1/forecast?latitude={la.ToString(CultureInfo.InvariantCulture)}"
                    + $"&longitude={lo.ToString(CultureInfo.InvariantCulture)}"
                    + "&current=temperature_2m,weather_code"
                    + "&daily=temperature_2m_max,temperature_2m_min,weather_code"
                    + "&timezone=auto&forecast_days=1";
            using var resp = await http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode)
                return Problem(statusCode: 502, title: "weather upstream error");
            using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            var cur = root.GetProperty("current");
            var temp = (int)Math.Round(cur.GetProperty("temperature_2m").GetDouble());
            // Der Tages-Code beschreibt "heute" besser als der Momentanwert.
            var daily = root.GetProperty("daily");
            int code = daily.GetProperty("weather_code")[0].GetInt32();
            int high = (int)Math.Round(daily.GetProperty("temperature_2m_max")[0].GetDouble());
            int low = (int)Math.Round(daily.GetProperty("temperature_2m_min")[0].GetDouble());
            var body = new WeatherResponse(
                temp, high, low, code,
                WeatherCodeToText(code), WeatherCodeToEmoji(code), WeatherCodeToSymbol(code));
            return Ok(body);
        }
        catch (OperationCanceledException) { throw; }
        catch { return Problem(statusCode: 502, title: "weather unavailable"); }
    }

    private static string WeatherCodeToEmoji(int code) => code switch
    {
        0 => "☀️",
        1 or 2 => "🌤️",
        3 => "☁️",
        45 or 48 => "🌫️",
        51 or 53 or 55 or 56 or 57 => "🌦️",
        61 or 63 or 65 or 66 or 67 => "🌧️",
        71 or 73 or 75 or 77 => "❄️",
        80 or 81 or 82 => "🌧️",
        85 or 86 => "🌨️",
        95 or 96 or 99 => "⛈️",
        _ => "🌡️"
    };

    // SF-Symbol-Namen (iOS 17+). Werden auf dem Client mit .symbolRenderingMode
    // multicolor eingefärbt.
    private static string WeatherCodeToSymbol(int code) => code switch
    {
        0 => "sun.max.fill",
        1 or 2 => "cloud.sun.fill",
        3 => "cloud.fill",
        45 or 48 => "cloud.fog.fill",
        51 or 53 or 55 or 56 or 57 => "cloud.drizzle.fill",
        61 or 63 or 65 or 66 or 67 => "cloud.rain.fill",
        71 or 73 or 75 or 77 => "snowflake",
        80 or 81 or 82 => "cloud.heavyrain.fill",
        85 or 86 => "cloud.snow.fill",
        95 or 96 or 99 => "cloud.bolt.rain.fill",
        _ => "thermometer.medium"
    };

    /// <summary>
    /// v1.10.117 — holt eine öffentliche Status-Seite, reduziert sie auf
    /// reinen Text und liefert eine kompakte, KI-lesbare Zusammenfassung.
    /// Robust gegen HTML-Änderungen (die KI liest den Text), timeout-sicher.
    /// </summary>
    private static async Task<string?> FetchStatusSummaryAsync(string url, IHttpClientFactory httpFactory, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)
            || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
            return null;
        try
        {
            var http = httpFactory.CreateClient();
            http.Timeout = TimeSpan.FromSeconds(5);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("NimShare-Status/1.0");
            using var resp = await http.GetAsync(u, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var html = await resp.Content.ReadAsStringAsync(ct);

            // Script/Style raus, dann alle Tags strippen, Whitespace kollabieren.
            html = System.Text.RegularExpressions.Regex.Replace(html, @"<script[\s\S]*?</script>", " ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            html = System.Text.RegularExpressions.Regex.Replace(html, @"<style[\s\S]*?</style>", " ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var text = System.Text.RegularExpressions.Regex.Replace(html, @"<[^>]+>", " ");
            text = System.Net.WebUtility.HtmlDecode(text);
            text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
            if (text.Length == 0) return null;
            // Auf einen kompakten, aussagekräftigen Ausschnitt begrenzen.
            return text.Length > 1200 ? text[..1200] : text;
        }
        catch { return null; }
    }

    private static string WeatherCodeToText(int code) => code switch
    {
        0 => "klar",
        1 or 2 => "leicht bewölkt",
        3 => "bewölkt",
        45 or 48 => "neblig",
        51 or 53 or 55 or 56 or 57 => "Nieselregen",
        61 or 63 or 65 or 66 or 67 => "Regen",
        71 or 73 or 75 or 77 => "Schnee",
        80 or 81 or 82 => "Schauer",
        85 or 86 => "Schneeschauer",
        95 or 96 or 99 => "Gewitter",
        _ => "wechselhaft"
    };

    /// <summary>
    /// Auto-summary for a file. Callable ANONYMOUSLY only if the visitor
    /// has landed via a valid share link (slug provided).
    /// </summary>
    [AllowAnonymous]
    // v1.12.25 (SECURITY, S10): anonym erreichbar und kostet pro Aufruf einen
    // KI-Request — enges Limit pro IP.
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("ai-branding")]
    [HttpPost("summary")]
    public async Task<IActionResult> Summary([FromBody] SummaryReq req,
        [FromServices] ILogger<AiController> log, CancellationToken ct)
    {
        var settings = await _ai.LoadAsync(ct);
        if (!settings.EnableAutoSummary || settings.Provider == AiProvider.Disabled)
            return Problem(statusCode: 503, title: "AI summary is disabled by the administrator.");
        if (string.IsNullOrWhiteSpace(req.Slug)) return BadRequest();

        // Only serve summaries for files behind a currently-valid share link.
        var link = await _db.ShareLinks
            .Include(l => l.File).ThenInclude(f => f!.Owner)
            .SingleOrDefaultAsync(l => l.Slug == req.Slug && l.FileId != null, ct);
        if (link is null || link.File is null) return NotFound();
        // v1.10.148: dieselben Access-Gates wie im Download-Pfad
        // (ShareController) enforced — vorher konnte ein Slug NACH
        // Download-Limit-Erreichung / trotz Allow-List-Restriktion die
        // KI-Zusammenfassung ziehen (Datenleck). IsActive prüft Revoked +
        // ExpiresAt + MaxDownloads atomic; AllowedEmails/OTP wird über den
        // Session-Gate-Cookie geprüft, den ShareController.Landing setzt.
        if (!link.IsActive(DateTimeOffset.UtcNow))
            return Problem(statusCode: 410, title: "Link no longer available");
        // v1.11.81: Passwort-Gate. Der Passwortschutz eines Share-Links wird per
        // Request im Download-Pfad geprüft und setzt KEINEN Session-Gate — ein
        // Angreifer mit nur dem Slug (ohne Passwort) konnte deshalb hier eine
        // KI-Zusammenfassung/Vision-Beschreibung des geschützten Inhalts ziehen
        // und das Passwort komplett umgehen. Konsistent mit ShareController.Preview
        // (Inline-Vorschau ist für passwortgeschützte Links ebenfalls gesperrt):
        // für passwortgeschützte Links gibt es keine anonyme KI-Zusammenfassung.
        if (link.PasswordHash is not null)
            return Problem(statusCode: 403, title: "Password required");
        // v1.11.13: Apple-5.1.1(i) — dieser Endpoint ist [AllowAnonymous] (der
        // Besucher ist nicht eingeloggt), schickt aber den Dateiinhalt des
        // FILE-OWNERS an den AI-Provider. Ohne dessen Zustimmung darf das
        // nicht passieren, egal von welchem Endpoint aus die Datei angefasst
        // wird — konsistent mit dem Owner-Consent-Gate in AiPostProcessor.
        if (link.File.Owner is null || link.File.Owner.AiConsentedAt is null)
            return Problem(statusCode: 403, title: "AI summary not available",
                detail: "The file owner has not consented to AI processing.");
        if (!string.IsNullOrWhiteSpace(link.AllowedEmails))
        {
            var gate = HttpContext.Session.GetString($"gate.{link.Slug}");
            if (gate != "ok")
                return Problem(statusCode: 403, title: "Recipient verification required");
        }

        var file = link.File;
        var lang = CurrentLanguageIso();
        // Cache hit only when the previously generated summary matches the
        // visitor's current language. A German summary served to an English
        // visitor would be jarring — better to spend the second AI call.
        if (!string.IsNullOrEmpty(file.AiSummary)
            && string.Equals(file.AiSummaryLang, lang, StringComparison.OrdinalIgnoreCase))
        {
            return Ok(new { summary = file.AiSummary, cached = true });
        }

        var provider = await _ai.CreateProviderAsync(ct);

        // Image files go through the vision endpoint of the provider — text
        // extraction returns nothing useful for them.
        string? summary;
        var contentTypeLower = (file.ContentType ?? "").ToLowerInvariant();
        if (contentTypeLower.StartsWith("image/"))
        {
            using var ms = new MemoryStream();
            await _blobs.DownloadToAsync(file.BlobPath, ms, ct);
            var bytes = ms.ToArray();
            var visionContentType = contentTypeLower;
            // v1.11.71: Marcus's Report — HEIC/HEIF (iPhone-Fotos) landete
            // unkonvertiert bei OpenAI's Vision-Endpoint, der nur png/jpeg/
            // gif/webp akzeptiert ("unsupported image" 400) — der rohe
            // Provider-Fehler wurde dabei 1:1 an den anonymen Besucher
            // durchgereicht. Gleiche Magick.NET-Konvertierung wie
            // ThumbnailService (HEIC→JPEG), hier synchron statt über die
            // Thumb-Queue, weil der Vision-Call die Bytes sofort braucht.
            if (visionContentType is "image/heic" or "image/heif" or "image/tiff" or "image/bmp")
            {
                try
                {
                    using var img = new MagickImage(bytes);
                    img.AutoOrient();
                    img.Format = MagickFormat.Jpeg;
                    img.Quality = 85;
                    using var jpegMs = new MemoryStream();
                    img.Write(jpegMs, MagickFormat.Jpeg);
                    bytes = jpegMs.ToArray();
                    visionContentType = "image/jpeg";
                }
                catch (Exception ex)
                {
                    log.LogWarning(ex, "HEIC/TIFF→JPEG-Konvertierung für Vision fehlgeschlagen. File={FileId}", file.Id);
                }
            }
            summary = await provider.DescribeImageAsync(bytes, visionContentType, lang, ct);
            if (string.IsNullOrWhiteSpace(summary))
            {
                // v1.10.20: NullAiProvider gets the specific reason from the
                // gateway (missing key vs. unprotect failed vs. Disabled).
                var openErr = (provider as OpenAiProvider)?.LastError;
                var geminiErr = (provider as GeminiProvider)?.LastError;
                var anthErr = (provider as AnthropicProvider)?.LastError;
                var creationFailure = provider is NullAiProvider ? _ai.LastProviderCreationFailure : null;
                var detail = openErr ?? geminiErr ?? anthErr ?? creationFailure
                    ?? $"AI provider is {provider.GetType().Name} (model: {settings.Model ?? "-"}). Provider gab keinen Text und keine Fehler-Ursache zurück — Server-Log prüfen.";
                log.LogWarning(
                    "Vision returned no result. Provider={ProviderType} Model={Model} File={FileId} ContentType={ContentType} OpenErr={OpenErr} GeminiErr={GeminiErr} AnthErr={AnthErr} CreateErr={CreateErr}",
                    provider.GetType().Name, settings.Model, file.Id, visionContentType, openErr, geminiErr, anthErr, creationFailure);
                // v1.11.71: der rohe Provider-Fehler (Modellname, interne
                // Fehlercodes) ging vorher 1:1 an anonyme Landing-Besucher —
                // Detail bleibt im Server-Log (siehe LogWarning oben), die
                // API-Antwort an den Client ist jetzt generisch.
                return Problem(statusCode: 502, title: "Vision returned no result.",
                    detail: "Die Zusammenfassung konnte nicht erstellt werden.");
            }
        }
        else
        {
            var text = await _ai.ExtractTextAsync(file.BlobPath, file.ContentType ?? "application/octet-stream", _blobs, ct);
            if (string.IsNullOrWhiteSpace(text))
                return Problem(statusCode: 415, title: "Cannot summarise this file type",
                    detail: "Text extraction is currently available for text and PDF files.");
            summary = await provider.SummarizeAsync(text, lang, ct);
        }
        if (string.IsNullOrWhiteSpace(summary))
            return Problem(statusCode: 502, title: "Summariser returned no result.");

        file.AiSummary = summary.Length > 1900 ? summary[..1900] : summary;
        file.AiSummaryLang = lang;
        await _db.SaveChangesAsync(ct);
        return Ok(new { summary = file.AiSummary, cached = false });
    }

    public record SummaryReq(string Slug);

    /// <summary>Draft a share-by-email cover text. Auth required.</summary>
    [Authorize(Policy = "ApiUser")]
    [HttpPost("draft-email")]
    public async Task<IActionResult> DraftEmail([FromBody] DraftReq req, [FromServices] ICurrentUserService users, CancellationToken ct)
    {
        var me = await users.GetOrProvisionAsync(User, ct);
        // v1.10.165: Apple-5.1.1(i) — Draft-Email schickt Dateiname + Kontext
        // an den Provider.
        if (AiConsentGuard.RequireOrReject(this, me) is IActionResult noConsent) return noConsent;
        var settings = await _ai.LoadAsync(ct);
        if (!settings.EnableDraftedShareEmails || settings.Provider == AiProvider.Disabled)
            return Problem(statusCode: 503, title: "AI-drafted emails are disabled.");

        var link = await _db.ShareLinks.Include(l => l.File)
            .SingleOrDefaultAsync(l => l.Id == req.LinkId && l.OwnerId == me.Id, ct);
        if (link is null || link.File is null) return NotFound();

        var provider = await _ai.CreateProviderAsync(ct);
        var lang = CurrentLanguageIso();
        // Route through the detail-carrying path for Gemini so v1.10.4's
        // thinking-token diagnostic actually reaches the client.
        string? draft; string? err = null;
        if (provider is GeminiProvider gp)
        {
            var (t, e) = await gp.GenerateWithDetailAsync(
                $"Draft a short, warm cover email (max 6 sentences, no markdown) in the language whose ISO code is '{lang}' from {me.DisplayName} accompanying the file '{link.File.Name}'.{(string.IsNullOrWhiteSpace(req.Context) ? "" : $" Context: {req.Context}.")} End with a signature that uses the sender's name.",
                0.6, 1024, ct);
            draft = t; err = e;
        }
        else
        {
            draft = await provider.DraftShareEmailAsync(me.DisplayName, link.File.Name, req.Context, lang, ct);
            if (string.IsNullOrWhiteSpace(draft))
            {
                err = (provider as OpenAiProvider)?.LastError
                    ?? (provider as AnthropicProvider)?.LastError
                    ?? (provider is NullAiProvider ? _ai.LastProviderCreationFailure : null);
            }
        }
        if (string.IsNullOrWhiteSpace(draft))
            return Problem(statusCode: 502, title: "Draft empty.",
                detail: err ?? $"AI-Provider {provider.GetType().Name} (Model={settings.Model ?? "-"}) lieferte weder Text noch Fehlerursache. Server-Log prüfen.");
        return Ok(new { draft });
    }

    public record DraftReq(Guid LinkId, string? Context);

    public record DraftTemplateReq(string Prompt, string? Locale, string? Kind);

    /// <summary>
    /// AI-drafts an email template (subject + body-markdown). Prompt is
    /// user-supplied ("Formal contract for a legal counterparty"); locale
    /// defaults to the user's PreferredCulture. The reply MUST include
    /// placeholder tokens like {{recipient.name}} and {{url}} — the frontend
    /// just shoves the result into the editor.
    ///
    /// v1.11.37 — Kind steuert Instruktion + erlaubte Platzhalter: bisher nur
    /// für SignatureInvite gedacht, jetzt auch für KeyStoreDelivery (Marcus's
    /// Key-Store-Lizenzschlüssel-Mail) mit eigenem Platzhalter-Satz.
    /// </summary>
    [Authorize(Policy = "ApiUser")]
    [HttpPost("draft-email-template")]
    public async Task<IActionResult> DraftEmailTemplate([FromBody] DraftTemplateReq req,
        [FromServices] ICurrentUserService users,
        [FromServices] ILogger<AiController> log,
        CancellationToken ct)
    {
        var me = await users.GetOrProvisionAsync(User, ct);
        // v1.10.165: Apple-5.1.1(i).
        if (AiConsentGuard.RequireOrReject(this, me) is IActionResult noConsent) return noConsent;
        var settings = await _ai.LoadAsync(ct);
        if (!settings.EnableDraftedShareEmails || settings.Provider == AiProvider.Disabled)
            return Problem(statusCode: 503, title: "AI-drafted emails are disabled.");

        var lang = string.IsNullOrWhiteSpace(req.Locale)
            ? (string.IsNullOrWhiteSpace(me.PreferredCulture) ? "en" : me.PreferredCulture)
            : req.Locale;
        var provider = await _ai.CreateProviderAsync(ct);

        var isKeyStore = string.Equals(req.Kind, "KeyStoreDelivery", StringComparison.OrdinalIgnoreCase);
        var promptShort = string.IsNullOrWhiteSpace(req.Prompt)
            ? (isKeyStore ? "license key delivery" : "signature request")
            : req.Prompt.Trim();
        var purpose = isKeyStore
            ? "an email that delivers a software license key to a customer"
            : "an email template used to invite a person to sign a document";
        var placeholderList = isKeyStore
            ? "{{customer.name}}, {{sender.name}}, {{key.type}}, {{key.value}}, {{item.name}}"
            : "{{recipient.name}}, {{sender.name}}, {{doc.title}}, {{url}}";
        var instruction = $"You are drafting {purpose}. " +
            $"Style/tone: {promptShort}. Write in the language whose ISO code is '{lang}'. " +
            $"Return EXACTLY two blocks, plain text, separated by a line 'BODY:':\n" +
            $"SUBJECT: <one-line subject>\nBODY:\n<3-6 short paragraphs of body>\n\n" +
            $"Include these Handlebars placeholders LITERALLY, so downstream code can substitute:\n" +
            $"{placeholderList}. " +
            $"Optionally include {{{{message}}}} in the body if relevant. Do NOT introduce other placeholders. " +
            $"Do not add greetings, disclaimers, HTML, or Markdown headings.";

        // v1.10.19: Universal-Fehlerpfad. Ruf Provider je nach Typ. Nach dem
        // Aufruf: LastError von JEDEM konkreten Provider abfragen (OpenAI +
        // Anthropic setzen den seit v1.10.19 auch, Gemini schon vorher).
        // Falls provider = NullAiProvider (kein API-Key persistiert), nennt
        // die Detail-Message das direkt.
        string? raw = null;
        string? err = null;
        if (provider is GeminiProvider gp)
        {
            var (draftedText, error) = await gp.GenerateWithDetailAsync(
                $"You are drafting {purpose}. Style: {promptShort}. Language ISO: {lang}. Return EXACTLY 'SUBJECT: <line>' then a newline 'BODY:' then 3–6 short paragraphs. Use these literal Handlebars placeholders: {placeholderList}. Optional: {{{{message}}}}. No HTML, no markdown headings.",
                0.6, 2048, ct);
            raw = draftedText; err = error;
        }
        else
        {
            raw = await provider.DraftShareEmailAsync(me.DisplayName, "", instruction, lang, ct);
            if (string.IsNullOrWhiteSpace(raw))
            {
                err = (provider as OpenAiProvider)?.LastError
                    ?? (provider as AnthropicProvider)?.LastError
                    ?? (provider is NullAiProvider ? _ai.LastProviderCreationFailure : null);
            }
        }
        if (string.IsNullOrWhiteSpace(raw))
        {
            log.LogWarning(
                "DraftEmailTemplate empty. Provider={ProviderType} SettingProvider={SP} Model={Model} err={Err}",
                provider.GetType().Name, settings.Provider, settings.Model, err);
            return Problem(statusCode: 502, title: "Draft empty.",
                detail: err ?? $"AI-Provider {provider.GetType().Name} (Model={settings.Model ?? "-"}) lieferte keinen Text und keine Fehlerursache. Server-Log prüfen.");
        }

        var (subject, body) = SplitSubjectBody(raw);
        return Ok(new { subject, body });
    }

    /// <summary>
    /// v1.10.75: Robuster Parser für LLM-Antworten die Subject + Body
    /// zurückliefern. Deckt 3 Varianten ab:
    ///  1. Klassisch: "SUBJECT: xxx\nBODY:\nBody..." — der Idealfall.
    ///  2. Nur SUBJECT-Präfix, kein BODY-Marker: erste Zeile ab "SUBJECT:"
    ///     ist der Betreff, alles danach ist Body. Marcus's Fall in
    ///     v1.10.74 — Email kam mit "SUBJECT: Kaffee-Maschine" als
    ///     erste Body-Zeile und leerem Betreff-Header raus.
    ///  3. Kein Marker: alles ist Body, erster non-empty Line als Subject.
    /// Wird auch von EmailInviteAsync/ManualRemind aufgerufen wenn der User
    /// ein Template hat wo Subject leer und BodyMarkdown ein "SUBJECT:…"
    /// Präfix enthält — dann fixen wir es beim Rendern.
    /// </summary>
    public static (string Subject, string Body) SplitSubjectBody(string raw)
    {
        var text = (raw ?? "").Trim();
        if (string.IsNullOrEmpty(text)) return ("", "");

        // v2.0.1: manche LLM-Antworten stellen ein Kategorie-/Stil-Label vor
        // die "SUBJECT:"-Zeile (z.B. "Formaler Vertrag / Unterschrift erbeten
        // \nSUBJECT: ..."), obwohl der Prompt "genau zwei Blöcke" verlangt.
        // Der strikte StartsWith-Check unten griff dann nicht, und die
        // komplette Präambel + die "SUBJECT:"-Zeile landeten wortwörtlich
        // im Email-Body (Marcus's Bug-Report: "SUBJECT: Einladung..." als
        // erste Zeile in der Mail vorm eigentlichen Anschreiben). Wir suchen
        // "SUBJECT:" daher auch außerhalb der Text-Startposition — aber nur
        // wenn die Präambel kurz/einzeilig ist, damit ein zufälliges
        // "SUBJECT:" mitten im echten Fließtext nicht fälschlich alles davor
        // verwirft.
        var subjectIdx = text.IndexOf("SUBJECT:", StringComparison.OrdinalIgnoreCase);
        if (subjectIdx > 0)
        {
            var preamble = text[..subjectIdx];
            if (!preamble.Contains('\n') && preamble.Trim().Length < 80)
            {
                text = text[subjectIdx..];
            }
        }

        var idx = text.IndexOf("BODY:", StringComparison.OrdinalIgnoreCase);
        if (idx > 0)
        {
            var before = text[..idx].Trim();
            var after = text[(idx + "BODY:".Length)..].Trim();
            var subject = before.StartsWith("SUBJECT:", StringComparison.OrdinalIgnoreCase)
                ? before["SUBJECT:".Length..].Trim() : before;
            return (subject, after);
        }
        // Kein BODY-Marker — Präfix-Parse
        if (text.StartsWith("SUBJECT:", StringComparison.OrdinalIgnoreCase))
        {
            var afterSubj = text["SUBJECT:".Length..];
            var nl = afterSubj.IndexOf('\n');
            if (nl > 0)
            {
                var subject = afterSubj[..nl].Trim();
                var body = afterSubj[(nl + 1)..].TrimStart('\r', '\n');
                return (subject, body);
            }
            return (afterSubj.Trim(), "");
        }
        // Kein Marker, kein Präfix — Fallback: alles bleibt Body, kein Betreff
        return ("", text);
    }

    private (string Subject, string Body) SplitSubjectBodyLegacy(string raw) => SplitSubjectBody(raw);


    // ── #3 Semantic search ─────────────────────────────────────────────────

    public record SearchReq(string Query, string Scope, Guid? GroupId, int Limit);
    public record SearchHit(Guid Id, string Name, double Score, string? Snippet, Guid? FolderId);

    /// <summary>
    /// Classic keyword search — runs a case-insensitive LIKE over the
    /// extracted-text column populated by the AI post-processor, plus the
    /// filename. Complements the semantic search — you find "invoice
    /// 47829" reliably even without a semantic model configured.
    /// </summary>
    [Authorize(Policy = "ApiUser")]
    [HttpPost("keyword-search")]
    public async Task<IActionResult> KeywordSearch([FromBody] SearchReq req,
        [FromServices] ICurrentUserService users, [FromServices] IFileAccessService access, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Query) || req.Query.Trim().Length < 2)
            return Ok(Array.Empty<SearchHit>());
        var me = await users.GetOrProvisionAsync(User, ct);
        var q = req.Query.Trim();
        var escaped = q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        var like = "%" + escaped + "%";

        // v1.10.104: Private-Public-Ordner respektieren — sonst leakt
        // die Volltextsuche Filenames+Snippets aus Ordnern, die der User
        // im Browser gar nicht sehen darf.
        var hidden = await access.GetHiddenPublicFolderIdsAsync(me, ct);
        var readable = access.ApplyReadFilter(
            _db.Files.Where(f => f.Status == NimShare.Core.Entities.StorageFileStatus.Ready), me, hidden);
        if (Enum.TryParse<NimShare.Core.Entities.FileScope>(req.Scope, true, out var sc))
        {
            readable = sc == NimShare.Core.Entities.FileScope.Group && req.GroupId is Guid g
                ? readable.Where(f => f.Scope == sc && f.GroupId == g)
                : readable.Where(f => f.Scope == sc);
        }
        var rows = await readable
            .Where(f => EF.Functions.Like(f.Name, like, "\\")
                || (f.ExtractedText != null && EF.Functions.Like(f.ExtractedText, like, "\\")))
            .OrderByDescending(f => f.CreatedAt)
            .Take(Math.Clamp(req.Limit, 1, 50))
            .Select(f => new { f.Id, f.Name, f.FolderId, f.ExtractedText })
            .ToListAsync(ct);
        var hits = rows.Select(r =>
        {
            var snippet = SnippetAround(r.ExtractedText, q, 160);
            return new SearchHit(r.Id, r.Name, 1.0, snippet, r.FolderId);
        }).ToList();
        return Ok(hits);
    }

    private static string? SnippetAround(string? text, string query, int radius)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var idx = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return text.Length > radius * 2 ? text[..(radius * 2)] : text;
        var start = Math.Max(0, idx - radius);
        var end = Math.Min(text.Length, idx + query.Length + radius);
        var s = text[start..end];
        return (start > 0 ? "…" : "") + s + (end < text.Length ? "…" : "");
    }

    [Authorize(Policy = "ApiUser")]
    [HttpPost("search")]
    public async Task<IActionResult> Search([FromBody] SearchReq req,
        [FromServices] ICurrentUserService users, [FromServices] IFileAccessService access, CancellationToken ct)
    {
        var me = await users.GetOrProvisionAsync(User, ct);
        // v1.10.165: Apple-5.1.1(i) — semantische Suche schickt die Query zum
        // Embedding-Provider, also Consent-pflichtig.
        if (AiConsentGuard.RequireOrReject(this, me) is IActionResult noConsent) return noConsent;
        var settings = await _ai.LoadAsync(ct);
        if (!settings.EnableSemanticSearch || settings.Provider == AiProvider.Disabled)
            return Problem(statusCode: 503, title: "Semantic search is disabled.");
        if (string.IsNullOrWhiteSpace(req.Query)) return BadRequest();
        var (ok, hits, err) = await RetrieveHitsAsync(req, me, access, ct);
        if (!ok) return err!;
        return Ok(hits);
    }

    /// <summary>Shared retrieval used by both Search and Chat — returns raw hits so
    /// Chat doesn't have to unpack an IActionResult.</summary>
    private async Task<(bool Ok, List<SearchHit> Hits, IActionResult? Error)> RetrieveHitsAsync(
        SearchReq req, User me, IFileAccessService access, CancellationToken ct)
    {
        var provider = await _ai.CreateProviderAsync(ct);
        var embedResult = await provider.EmbedAsync(req.Query, ct);
        if (embedResult is null) return (false, new(), Problem(statusCode: 502, title: "Provider does not support embeddings."));
        var (qv, queryModel) = embedResult.Value;

        // v1.10.104: siehe KeywordSearch — Private-Ordner filtern.
        var hidden = await access.GetHiddenPublicFolderIdsAsync(me, ct);
        var readable = access.ApplyReadFilter(_db.Files.Where(f => f.Status == NimShare.Core.Entities.StorageFileStatus.Ready), me, hidden);
        if (Enum.TryParse<NimShare.Core.Entities.FileScope>(req.Scope, true, out var sc))
        {
            readable = sc == NimShare.Core.Entities.FileScope.Group && req.GroupId is Guid g
                ? readable.Where(f => f.Scope == sc && f.GroupId == g)
                : readable.Where(f => f.Scope == sc);
        }
        var fileIds = await readable.Select(f => f.Id).ToListAsync(ct);
        if (fileIds.Count == 0) return (true, new(), null);

        // v2.0.4: erst nach dem AKTUELLEN Query-Embedding-Modell filtern,
        // bevor überhaupt verglichen wird — vorher wurde nur die Vektor-Länge
        // geprüft, was zwei Probleme machte: (1) unterschiedliche Modelle mit
        // zufällig gleicher Dimension lieferten Cosine-Werte aus inkompatiblen
        // Vektorräumen (technisch berechenbar, semantisch Unsinn), (2) bei
        // unterschiedlicher Dimension (der häufigere Fall bei Gemini's
        // Fallback-Kaskade, siehe AiProvider.cs) wurden ALLE Zeilen übersprungen
        // → 0 Treffer, "Keine passenden Dateien gefunden" trotz vorhandener
        // Embeddings. Marcus's Bug-Report: Chat/Suche antworten fast nie.
        var embsAll = await _db.FileEmbeddings.Where(e => fileIds.Contains(e.FileId)).ToListAsync(ct);
        var embs = embsAll.Where(e => e.Model == queryModel).ToList();
        // v1.11.82: 0 Treffer trotz vorhandener Embeddings = Modell-Label-
        // Mismatch (Index mit anderem Modell als die aktuelle Query). War bislang
        // still ("Keine passenden Dateien") — jetzt sichtbar im Log, damit ein
        // gezieltes Relabel/Re-Embed entschieden werden kann statt blind (und
        // riskant) zu reindexieren. Siehe Vorfall 2026-08-05.
        if (embs.Count == 0 && embsAll.Count > 0)
        {
            var storedModels = string.Join(", ", embsAll.Select(e => e.Model).Distinct());
            Console.Error.WriteLine(
                $"[Retrieve] Embedding-Modell-Mismatch: query='{queryModel}', gespeichert=[{storedModels}] über {embsAll.Count} Embeddings. Relabel oder gezieltes Re-Embed nötig.");
        }
        var scored = new List<(Guid Id, double Score)>();
        foreach (var e in embs)
        {
            var vec = new float[e.Vector.Length / 4];
            Buffer.BlockCopy(e.Vector, 0, vec, 0, e.Vector.Length);
            if (vec.Length != qv.Length) continue;
            scored.Add((e.FileId, Cosine(qv, vec)));
        }
        var top = scored.OrderByDescending(x => x.Score).Take(Math.Clamp(req.Limit, 1, 50)).ToList();
        var topIds = top.Select(x => x.Id).ToList();
        var byId = await _db.Files.Where(f => topIds.Contains(f.Id))
            .Select(f => new { f.Id, f.Name, f.FolderId, f.AiSummary }).ToDictionaryAsync(x => x.Id, ct);
        var hits = top.Where(t => byId.ContainsKey(t.Id)).Select(t =>
        {
            var f = byId[t.Id];
            return new SearchHit(t.Id, f.Name, Math.Round(t.Score, 4), f.AiSummary?[..Math.Min(160, f.AiSummary.Length)], f.FolderId);
        }).ToList();
        return (true, hits, null);
    }

    private static double Cosine(float[] a, float[] b)
    {
        double dot = 0, na = 0, nb = 0;
        for (int i = 0; i < a.Length; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        var d = Math.Sqrt(na) * Math.Sqrt(nb);
        return d == 0 ? 0 : dot / d;
    }

    // v1.10.112 — RAG-Passagen-Auswahl (keyword-basiert, ohne Embedding-Call).
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "der","die","das","und","oder","ein","eine","ist","sind","wie","was","wo","wer",
        "the","and","or","a","an","is","are","how","what","where","who","of","to","in","for","on","with","kann","man"
    };

    private static List<string> Tokenize(string s) =>
        System.Text.RegularExpressions.Regex.Split(s.ToLowerInvariant(), @"[^\p{L}\p{Nd}]+")
            .Where(t => t.Length >= 3 && !StopWords.Contains(t))
            .Distinct().ToList();

    /// <summary>
    /// Wählt aus dem Volltext das für die Frage relevanteste Fenster: Text in
    /// Absätze splitten, jeden Absatz nach Query-Term-Treffern scoren, die
    /// besten aneinanderreihen bis maxChars erreicht ist. Findet keine Terme
    /// Treffer (z. B. sehr kurze/leere Frage), fällt auf den Textanfang zurück.
    /// </summary>
    private static string SelectRelevantWindow(string text, List<string> queryTerms, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        text = text.Replace("\r", "");
        if (text.Length <= maxChars) return text;
        if (queryTerms.Count == 0) return text[..maxChars];

        // Absätze (mind. Doppel-Zeilenumbruch), sonst grob in 400er-Blöcke.
        var paras = text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(p => p.Length > 600
                ? SplitEvery(p, 500)
                : new[] { p })
            .ToList();
        var scored = paras.Select((p, idx) =>
        {
            var lower = p.ToLowerInvariant();
            var score = queryTerms.Sum(t => CountOccurrences(lower, t));
            return (Para: p.Trim(), Score: score, Idx: idx);
        })
        .Where(x => x.Score > 0)
        .OrderByDescending(x => x.Score)
        .ToList();

        if (scored.Count == 0) return text[..maxChars];

        // Beste Absätze in ursprünglicher Reihenfolge zusammenfügen bis maxChars.
        var chosen = scored.Take(8).OrderBy(x => x.Idx).Select(x => x.Para).ToList();
        var sb = new System.Text.StringBuilder();
        foreach (var p in chosen)
        {
            if (sb.Length + p.Length + 2 > maxChars) { sb.Append("…\n"); break; }
            sb.Append(p).Append("\n\n");
        }
        return sb.ToString().Trim();
    }

    private static IEnumerable<string> SplitEvery(string s, int n)
    {
        for (int i = 0; i < s.Length; i += n)
            yield return s.Substring(i, Math.Min(n, s.Length - i));
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        int count = 0, idx = 0;
        while ((idx = haystack.IndexOf(needle, idx, StringComparison.Ordinal)) != -1) { count++; idx += needle.Length; }
        return count;
    }

    // ── #7 Chat with files (RAG over embeddings) ───────────────────────────

    public record ChatReq(string Question, string Scope, Guid? GroupId);

    [Authorize(Policy = "ApiUser")]
    [HttpPost("chat")]
    public async Task<IActionResult> Chat([FromBody] ChatReq req,
        [FromServices] ICurrentUserService users, [FromServices] IFileAccessService access, CancellationToken ct)
    {
        var meChat = await users.GetOrProvisionAsync(User, ct);
        if (AiConsentGuard.RequireOrReject(this, meChat) is IActionResult noConsent) return noConsent;
        var settings = await _ai.LoadAsync(ct);
        if (!settings.EnableChatWithFiles || settings.Provider == AiProvider.Disabled)
            return Problem(statusCode: 503, title: "Chat mit Dateien ist deaktiviert.",
                detail: "Einstellungen → AI-Gateway: 'Chat with your files' aktivieren und einen Provider konfigurieren.");
        if (!settings.EnableSemanticSearch)
            return Problem(statusCode: 503, title: "Chat braucht semantische Suche.",
                detail: "Einstellungen → AI-Gateway: 'Semantische Suche' zusätzlich aktivieren — Chat findet Dokumente über Embeddings.");
        if (string.IsNullOrWhiteSpace(req.Question)) return BadRequest();

        // v1.10.76: der bisherige Check nur auf f.OwnerId == me.Id sagte "keine
        // Embeddings" wenn der User zwar Files sehen kann, sie aber nicht selbst
        // hochgeladen hat (Public-Scope, Direct-Shares, Gruppen-Files). Marcus's
        // Report: "hab schon oft Reindex gedrückt, kommt immer 'keine Embeddings'"
        // — genau dieser Fall. Jetzt: Embeddings sind global, jeder User darf sie
        // via Chat verwenden — Access-Check läuft eh später im RetrieveHitsAsync.
        var me = await users.GetOrProvisionAsync(User, ct);
        var anyEmbedding = await _db.FileEmbeddings.AnyAsync(ct);
        if (!anyEmbedding)
        {
            // v1.10.93: Rolle-abhängige Meldung — Marcus's Feedback: „normale
            // User bekommen technische Fehlermeldung die für sie nicht
            // umsetzbar ist". Admin sieht die actionable Meldung, User eine
            // freundliche „warte auf Indexierung"-Nachricht.
            var isAdmin = me.Role == UserRole.Admin;
            var detail = isAdmin
                ? "Die semantische Suche braucht Embeddings. Klicke unter Einstellungen › AI-Gateway auf 'Neu indexieren' — wenn danach immer noch nichts da ist, ist wahrscheinlich der AI-Provider (API-Key/Modell) nicht korrekt konfiguriert. Server-Log prüfen: die Zeile 'Embed returned null' zeigt den Provider-Fehler."
                : "Der AI-Chat ist noch nicht bereit — deine Administratorin muss die Dokumente einmalig indexieren. Bitte gib ihr einen kurzen Hinweis und versuche es später erneut.";
            return Problem(statusCode: 503,
                title: isAdmin ? "Noch keine indexierten Dokumente." : "AI-Chat noch nicht bereit",
                detail: detail);
        }

        // v1.10.112: mehr Kandidaten (8 statt 6) — bessere Abdeckung bei
        // umfangreicher Dokumentation.
        var (ok, hits, err) = await RetrieveHitsAsync(new SearchReq(req.Question, req.Scope, req.GroupId, 8), me, access, ct);
        if (!ok) return err!;
        if (hits.Count == 0)
            return Ok(new { answer = string.Empty, citations = Array.Empty<SearchHit>() });

        // v1.10.112: Kern-Verbesserung für „Antworten stecken tief im Doku".
        // Vorher fütterte der Chat nur die 2-3-Satz-AiSummary (bzw. die ersten
        // 800 Zeichen) — Details im Fließtext waren unsichtbar. Jetzt ziehen
        // wir den VOLLEN extrahierten Text jedes Treffers und picken die
        // frage-relevanten Absätze per Keyword-Scoring (~1800 Zeichen/Doc).
        // Kein Embedding-Call pro Chunk → günstig, keine Migration nötig.
        var hitIds = hits.Select(h => h.Id).ToArray();
        var files = await _db.Files
            .Where(f => hitIds.Contains(f.Id))
            .ToDictionaryAsync(f => f.Id, ct);
        var queryTerms = Tokenize(req.Question);
        var passages = new List<string>();
        // v1.11.66: zwei Fixes gegen "Zeitüberschreitung" beim KI-Chat (Marcus's
        // Report): (1) frisch extrahierter Text wurde bisher NIE zurück auf
        // file.ExtractedText geschrieben — jede Chat-Frage bezahlte die volle
        // OCR/Extraktions-Kosten für dieselben Dateien erneut. Jetzt gecacht
        // (gleiche 200k-Zeichen-Kappung wie AiPostProcessor). (2) Extraktion
        // läuft sequenziell mit je bis zu 30s pro Datei (bis zu 8 Treffer) —
        // ohne Gesamt-Budget summierte sich das leicht auf mehrere Minuten,
        // weit über den 60s-Client-Timeout. Ab hier: Zeitbudget für Live-
        // Extraktion — ist es aufgebraucht, fällt der Rest auf AiSummary/Name
        // zurück statt weiter frisch zu extrahieren.
        var extractionBudget = System.Diagnostics.Stopwatch.StartNew();
        var extractionBudgetExceeded = false;
        for (int i = 0; i < hits.Count; i++)
        {
            if (!files.TryGetValue(hits[i].Id, out var file)) continue;
            string fullText;
            if (!string.IsNullOrWhiteSpace(file.ExtractedText))
            {
                fullText = file.ExtractedText;
            }
            else if (!extractionBudgetExceeded && extractionBudget.Elapsed < TimeSpan.FromSeconds(35))
            {
                var extracted = await _ai.ExtractTextAsync(file.BlobPath, file.ContentType, _blobs, ct);
                if (!string.IsNullOrWhiteSpace(extracted))
                {
                    file.ExtractedText = extracted.Length > 200_000 ? extracted[..200_000] : extracted;
                    fullText = extracted;
                }
                else
                {
                    fullText = file.AiSummary ?? file.Name;
                }
                if (extractionBudget.Elapsed >= TimeSpan.FromSeconds(35)) extractionBudgetExceeded = true;
            }
            else
            {
                extractionBudgetExceeded = true;
                fullText = file.AiSummary ?? file.Name;
            }
            var relevant = SelectRelevantWindow(fullText, queryTerms, maxChars: 1800);
            passages.Add($"[{i + 1}] {file.Name}:\n{relevant}");
        }
        await _db.SaveChangesAsync(ct);
        var provider = await _ai.CreateProviderAsync(ct);
        var lang = CurrentLanguageIso();
        var answer = await provider.ChatAnswerAsync(req.Question, passages, lang, ct);
        return Ok(new { answer, citations = hits });
    }

    /// <summary>Backfill embeddings for existing files owned by the caller.
    /// The upload-time post-processor only runs for NEW uploads; without this,
    /// enabling "Chat mit Dateien" on a mature account leaves the semantic
    /// search table empty and the chat looks broken. Fires each file at the
    /// existing IAiPostProcessor pipeline — same tags/embeds/summaries as at
    /// upload time.</summary>
    [Authorize(Policy = "ApiUser")]
    [HttpPost("reindex")]
    public async Task<IActionResult> Reindex(
        [FromServices] ICurrentUserService users,
        [FromServices] IAiPostProcessor post,
        CancellationToken ct)
    {
        var settings = await _ai.LoadAsync(ct);
        if (settings.Provider == AiProvider.Disabled)
            return Problem(statusCode: 503, title: "AI Gateway ist deaktiviert.");
        var me = await users.GetOrProvisionAsync(User, ct);

        // v1.11.84: aktuelles Embedding-Modell live ermitteln (Ping-Embed).
        // Vorher nahm Reindex NUR Dateien ganz ohne Embedding — Dateien mit
        // einem Embedding aus einem ANDEREN Modell (z.B. Alt-Bestand aus einer
        // früheren Gemini-Phase) wurden übersprungen und blieben für die
        // aktuelle Query unbrauchbar → dauerhaft "0 Treffer". Jetzt: alles neu
        // einreihen, das KEIN Embedding im aktuellen Modell hat (fehlend ODER
        // veraltetes Label). Der Post-Processor aktualisiert die Zeile in-place.
        // Sicher dank v1.11.82 (Größen-Cap + Parallelität 1).
        string? currentModel = null;
        try
        {
            var provider = await _ai.CreateProviderAsync(ct);
            var ping = await provider.EmbedAsync("ping", ct);
            if (ping is { } p) currentModel = p.Model;
        }
        catch { /* Ping fehlgeschlagen → Fallback auf "nur fehlende" unten. */ }

        IQueryable<StorageFile> q = _db.Files.Where(f => f.Status == StorageFileStatus.Ready);
        if (currentModel is not null)
            q = q.Where(f => !_db.FileEmbeddings.Any(e => e.FileId == f.Id && e.Model == currentModel));
        else
            q = q.Where(f => !_db.FileEmbeddings.Any(e => e.FileId == f.Id));
        if (me.Role != UserRole.Admin)
            q = q.Where(f => f.OwnerId == me.Id);
        // Cap the batch — anything larger and the async queue would swamp the
        // provider quota. Callers can re-hit this endpoint later.
        var ids = await q.OrderByDescending(f => f.CreatedAt).Take(500).Select(f => f.Id).ToListAsync(ct);
        foreach (var id in ids) post.QueueForFile(id);
        return Ok(new { queued = ids.Count, currentModel });
    }

    /// <summary>v1.11.83: Admin-Diagnose für den KI-Chat/Suche-"0 Treffer"-Fall.
    /// Zeigt, mit welchem Embedding-Modell-Label die vorhandenen Vektoren
    /// gespeichert sind vs. welches Label die aktuelle Query erzeugt — ein
    /// Mismatch ist die Ursache für "Keine passenden Dateien" trotz Index
    /// (siehe RetrieveHitsAsync). Rein lesend; als Admin im Browser aufrufbar:
    /// GET /api/v1/ai/embedding-stats</summary>
    [Authorize(Policy = "ApiUser")]
    [HttpGet("embedding-stats")]
    public async Task<IActionResult> EmbeddingStats(
        [FromServices] ICurrentUserService users, CancellationToken ct)
    {
        var me = await users.GetOrProvisionAsync(User, ct);
        if (me.Role != UserRole.Admin)
            return Problem(statusCode: 403, title: "Nur für Admins.");

        // Nur die Modell-Labels laden (nicht die Vektor-Bytes) und im Speicher
        // gruppieren — leicht und ohne EF-GroupBy-Übersetzungsrisiko auf SQLite.
        var labels = await _db.FileEmbeddings.Select(e => e.Model).ToListAsync(ct);
        var storedModels = labels
            .GroupBy(m => m)
            .Select(g => new { model = g.Key, count = g.Count() })
            .OrderByDescending(x => x.count)
            .ToList();

        var totalEmbeddings = labels.Count;
        var readyFiles = await _db.Files.CountAsync(
            f => f.Status == StorageFileStatus.Ready, ct);
        var filesWithoutEmbedding = await _db.Files.CountAsync(
            f => f.Status == StorageFileStatus.Ready
                 && !_db.FileEmbeddings.Any(e => e.FileId == f.Id), ct);

        // Aktuelles Query-Modell live ermitteln (ein billiger Ping-Embed).
        string? queryModel = null;
        string? providerError = null;
        try
        {
            var provider = await _ai.CreateProviderAsync(ct);
            var res = await provider.EmbedAsync("ping", ct);
            if (res is { } r) queryModel = r.Model;
            else providerError = (provider as OpenAiProvider)?.LastError
                              ?? (provider as GeminiProvider)?.LastError
                              ?? "Provider lieferte kein Embedding.";
        }
        catch (Exception ex) { providerError = ex.Message; }

        // v1.11.84: brauchbar = Embeddings, deren Label dem aktuellen Query-
        // Modell entspricht; alle anderen (z.B. Alt-Bestand aus Gemini-Phase)
        // sind für die Query unbrauchbar, auch wenn EINZELNE passen.
        var usableEmbeddings = queryModel is null ? 0
            : storedModels.Where(s => s.model == queryModel).Sum(s => s.count);
        var staleEmbeddings = totalEmbeddings - usableEmbeddings;
        var mismatch = queryModel != null && staleEmbeddings > 0;

        return Ok(new
        {
            queryModel,
            providerError,
            storedModels,
            totalEmbeddings,
            usableEmbeddings,
            staleEmbeddings,
            readyFiles,
            filesWithoutEmbedding,
            mismatch,
            hint = totalEmbeddings == 0
                ? "Keine Embeddings vorhanden — Index ist leer."
                : staleEmbeddings > 0
                    ? $"{staleEmbeddings} von {totalEmbeddings} Embeddings stammen aus einem anderen Modell und sind für die aktuelle Query unbrauchbar. 'Neu indexieren' (ab v1.11.84) embeddet sie neu."
                    : "Alle Embeddings passen zum aktuellen Query-Modell."
        });
    }

    // ── #4 Guided upload-request cover email ───────────────────────────────

    public record GuidedUrReq(Guid LinkId, string RecipientEmail, string? Context);

    [Authorize(Policy = "ApiUser")]
    [HttpPost("draft-upload-request")]
    public async Task<IActionResult> DraftUploadRequest([FromBody] GuidedUrReq req,
        [FromServices] ICurrentUserService users, CancellationToken ct)
    {
        var settings = await _ai.LoadAsync(ct);
        if (!settings.EnableGuidedUploadRequests || settings.Provider == AiProvider.Disabled)
            return Problem(statusCode: 503, title: "Guided upload requests are disabled.");
        var me = await users.GetOrProvisionAsync(User, ct);
        // v1.11.13: Apple-5.1.1(i) — dieser Draft schickt die Empfänger-Email
        // UND den Namen des Users an den Provider; das braucht explizite
        // Zustimmung wie jeder andere AI-Endpoint auch. War hier vorher
        // vergessen (Konsent-Nacharbeit für die erste Ablehnung unvollständig).
        if (AiConsentGuard.RequireOrReject(this, me) is IActionResult noConsent) return noConsent;
        var link = await _db.UploadRequests.SingleOrDefaultAsync(l => l.Id == req.LinkId && l.OwnerId == me.Id, ct);
        if (link is null) return NotFound();
        var provider = await _ai.CreateProviderAsync(ct);
        var lang = CurrentLanguageIso();
        string? draft; string? err = null;
        if (provider is GeminiProvider gp)
        {
            var (t, e) = await gp.GenerateWithDetailAsync(
                $"Draft a short cover email in the language whose ISO code is '{lang}' from {me.DisplayName} asking {req.RecipientEmail} to upload a file. Adapt tone to the recipient's email domain.{(string.IsNullOrWhiteSpace(req.Context) ? "" : $" Context: {req.Context}.")} Under 5 sentences, no markdown.",
                0.6, 1024, ct);
            draft = t; err = e;
        }
        else
        {
            draft = await provider.DraftUploadRequestAsync(me.DisplayName, req.RecipientEmail, req.Context, lang, ct);
            if (string.IsNullOrWhiteSpace(draft))
            {
                err = (provider as OpenAiProvider)?.LastError
                    ?? (provider as AnthropicProvider)?.LastError
                    ?? (provider is NullAiProvider ? _ai.LastProviderCreationFailure : null);
            }
        }
        if (string.IsNullOrEmpty(draft))
            return Problem(statusCode: 502, title: "Draft empty.",
                detail: err ?? $"AI-Provider {provider.GetType().Name} (Model={settings.Model ?? "-"}) lieferte weder Text noch Fehlerursache. Server-Log prüfen.");
        return Ok(new { draft });
    }
}
