using ImageMagick;

namespace NimShare.Api.Services;

/// <summary>
/// v1.12.25 (Z3): prozessweite ImageMagick-Grenzen gegen Dekompressionsbomben
/// und Speicherabstürze. Vorher setzte nur der statische Konstruktor des
/// AiBrandingController die Limits — der Vorschaubild-Worker (Album-Uploads
/// anonymer Gäste!) lief ungeschützt, wenn kein Branding-Aufruf vorausging.
/// Wird einmal beim Start aufgerufen.
/// </summary>
public static class MagickLimits
{
    /// <summary>Größte Quelldatei, die der Vorschaubild-Worker in den Speicher lädt.</summary>
    public const long MaxThumbnailSourceBytes = 80L * 1024 * 1024;

    private static int _applied;

    public static void Apply()
    {
        if (Interlocked.Exchange(ref _applied, 1) == 1) return;
        try
        {
            ResourceLimits.Memory = 256UL * 1024 * 1024;   // darüber: Pixel-Cache auf Platte
            ResourceLimits.Disk = 1024UL * 1024 * 1024;    // harte Obergrenze
            ResourceLimits.Width = 16384;
            ResourceLimits.Height = 16384;
            ResourceLimits.Area = 150UL * 1000 * 1000;     // 150 MP (Kameras bis 100 MP passen)
        }
        catch (Exception ex)
        {
            // Native Bibliothek nicht ladbar (siehe ThumbnailService._disabled) —
            // dann wird ohnehin nichts dekodiert.
            Console.Error.WriteLine("[STARTUP] ImageMagick-Limits nicht gesetzt: " + ex.Message);
        }
    }
}
