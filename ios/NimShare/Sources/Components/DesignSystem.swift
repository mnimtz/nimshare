import SwiftUI

// MARK: - Redesign Design System (v2, pilot: Home only)
//
// Additive to the existing `Theme` enum (Theme.swift) — nothing already in
// use elsewhere (Theme.brandBlue, .brandNavy, .cardBackground,
// .warnRed, .aiBlueTintBg, Color.hashTint) is touched, so every other
// screen keeps its exact current look. These new tokens are what the
// redesigned screens (starting with Home) build on. Reuses the existing
// `Color(hex:)` initializer from FileFormatBadge.swift instead of
// redeclaring it.
//
// Source: nimshare-handoff design brief, "playful/soft" direction (Turn 1 ·
// Option 1a). Richtung B „Kettenglied“ (14.12.2026): Farben auf Akzent
// #1f5fd6 / Nacht #0b2552 / Eis #7fc0ff / Papier #f5f7fb umgestellt, Schrift
// ist jetzt die Systemschrift (SF Pro) statt Red Hat Display — wie auf der
// Website und nimtz.app. Quelle: docs/design/richtung-b/README.md.

extension Theme {
    // MARK: Colors — semantic (adapt to color scheme automatically)

    static let bgTop = Color.dynamic(light: Color(hex: 0xF5F7FB), dark: Color(hex: 0x06142E))
    static let bgBottom = Color.dynamic(light: Color(hex: 0xEEF2F9), dark: Color(hex: 0x040D1F))
    static let surface2 = Color.dynamic(light: Color(hex: 0xFFFFFF), dark: Color(hex: 0x101C33))
    static let surfaceMuted = Color.dynamic(light: Color(hex: 0xEEF1F6), dark: Color.white.opacity(0.06))
    static let border2 = Color.dynamic(light: Color(hex: 0x0B2552).opacity(0.08), dark: Color.white.opacity(0.08))

    static let textPrimary = Color.dynamic(light: Color(hex: 0x17161A), dark: Color(hex: 0xEEF2FA))
    static let textSecondary = Color.dynamic(light: Color(hex: 0x17161A).opacity(0.6), dark: Color(hex: 0xEEF2FA).opacity(0.6))
    static let textTertiary = Color.dynamic(light: Color(hex: 0x17161A).opacity(0.42), dark: Color(hex: 0xEEF2FA).opacity(0.42))

    // MARK: Colors — brand (redesign palette)

    static let navy = Color(hex: 0x0B2552)
    static let navyDark2 = Color(hex: 0x06142E)
    /// v2.0.1: `navy` itself stays fixed (used for solid fills — buttons,
    /// gradients, chat bubbles — where contrast comes from the fill, not
    /// from being read as icon/text foreground). Everywhere `navy` was used
    /// as `.foregroundStyle`/icon tint on top of the app's own adaptive
    /// background, it went near-invisible in dark mode (dark navy on
    /// near-black). `navyFg` is the adaptive variant for that case.
    static let navyFg = Color.dynamic(light: Color(hex: 0x0B2552), dark: Color(hex: 0x7FC0FF))
    /// Richtung B: Akzent #1f5fd6; im dunklen Modus heller (#5b9bff), damit Text und Icons lesbar bleiben.
    static let cyan = Color.dynamic(light: Color(hex: 0x1F5FD6), dark: Color(hex: 0x5B9BFF))
    static let cyanBright = Color(hex: 0x7FC0FF)
    /// Richtung B: Gelb nur noch als Signal (Warnung, Favorit) — als gedämpftes Bernstein,
    /// damit es auch als Text auf Weiß lesbar ist (vorher #FFC600, kaum lesbar).
    static let yellow = Color.dynamic(light: Color(hex: 0xB7791F), dark: Color(hex: 0xF2C14E))
    static let yellowDeep = Color(hex: 0xF59E0B)

    // MARK: Colors — status

    static let success2 = Color(hex: 0x1F9D5B)
    static let warn2 = Color(hex: 0xEA580C)
    static let danger2 = Color(hex: 0xDC2626)

    // MARK: Gradients

    static let bgGradient = LinearGradient(colors: [bgTop, bgBottom], startPoint: .top, endPoint: .bottom)
    static let heroGradient = LinearGradient(colors: [Color(hex: 0x06142E), navy, Color(hex: 0x163A7A), Color(hex: 0x1F5FD6)], startPoint: .topLeading, endPoint: .bottomTrailing)

    // MARK: Spacing scale (pt)
    enum Space {
        static let xxs: CGFloat = 2
        static let xs: CGFloat = 4
        static let s: CGFloat = 8
        static let sm: CGFloat = 10
        static let md: CGFloat = 12
        static let lg: CGFloat = 16
        static let xl: CGFloat = 20
        static let xxl: CGFloat = 24
        static let xxxl: CGFloat = 32
    }

    // MARK: Corner radii
    enum Radius2 {
        static let chip: CGFloat = 20
        static let card: CGFloat = 14
        static let cardLarge: CGFloat = 22
        static let hero: CGFloat = 26
    }
}

// MARK: - Color helpers

extension Color {
    /// Dynamic color — picks between light + dark variant based on the
    /// current trait environment (works outside SwiftUI's `.foregroundStyle`
    /// call site too, unlike `@Environment(\.colorScheme)`).
    static func dynamic(light: Color, dark: Color) -> Color {
        Color(UIColor { trait in
            trait.userInterfaceStyle == .dark ? UIColor(dark) : UIColor(light)
        })
    }
}

// MARK: - Typography

enum TFont {
    // Richtung B: Systemschrift (SF Pro / SF Mono).

    static let titleXL = Font.system(size: 28, weight: .bold)
    static let titleL = Font.system(size: 22, weight: .bold)
    static let titleM = Font.system(size: 18, weight: .bold)
    static let titleS = Font.system(size: 15, weight: .bold)
    static let bodyL = Font.system(size: 14, weight: .regular)
    static let bodyM = Font.system(size: 13, weight: .regular)
    static let bodyS = Font.system(size: 12, weight: .medium)
    static let caption = Font.system(size: 11, weight: .medium)
    static let micro = Font.system(size: 10, weight: .bold)
    static let mono12 = Font.system(size: 12, weight: .semibold, design: .monospaced)
}

// MARK: - Card modifier

extension View {
    /// Standard redesign card treatment: surface bg + hairline border +
    /// rounded corners + soft shadow.
    func rsCard(radius: CGFloat = Theme.Radius2.card, padding: CGFloat = 14) -> some View {
        self
            .padding(padding)
            .background(RoundedRectangle(cornerRadius: radius, style: .continuous).fill(Theme.surface2))
            .overlay(RoundedRectangle(cornerRadius: radius, style: .continuous).stroke(Theme.border2, lineWidth: 1))
            .shadow(color: .black.opacity(0.05), radius: 8, x: 0, y: 4)
    }
}

// MARK: - Section header

struct RSSectionHeader: View {
    // v2.1.0 (Codecheck A2): LocalizedStringKey statt String — vorher wurden
    // alle Abschnitts-Titel nie übersetzt (String-Init von Text lokalisiert nicht).
    let title: LocalizedStringKey
    var trailing: LocalizedStringKey? = nil
    var trailingAction: (() -> Void)? = nil
    var body: some View {
        HStack {
            Text(title)
                .textCase(.uppercase)
                .font(TFont.micro)
                .kerning(0.8)
                .foregroundStyle(Theme.textSecondary)
            Spacer()
            if let t = trailing {
                Button(action: { trailingAction?() }) {
                    Text(t).font(TFont.bodyS.weight(.semibold)).foregroundStyle(Theme.cyan)
                }
                .buttonStyle(.plain)
            }
        }
        .padding(.horizontal, Theme.Space.xl)
        .padding(.top, Theme.Space.lg)
        .padding(.bottom, Theme.Space.s)
    }
}

// MARK: - Weather chip (real data — NimShareAPI.WeatherInfo)

struct RSWeatherChip: View {
    let weather: NimShareAPI.WeatherInfo
    var body: some View {
        HStack(spacing: 8) {
            // v1.11.71: Marcus's Report "Wetter-Logo nicht erkennbar" — die
            // Multicolor-Wettersymbole (z.B. cloud.fill) sind bei bewölktem
            // Wetter fast weiß/hellgrau und verschwanden auf dem hellen
            // Chip-Hintergrund. Getönter Kreis dahinter sorgt für Kontrast
            // unabhängig vom Wettercode.
            ZStack {
                Circle().fill(Theme.cyan.opacity(0.14)).frame(width: 32, height: 32)
                Image(systemName: weather.sfSymbol)
                    .symbolRenderingMode(.multicolor)
                    .font(.system(size: 17))
            }
            VStack(alignment: .leading, spacing: 1) {
                Text("\(weather.tempC)°").font(TFont.titleS).foregroundStyle(Theme.textPrimary)
                Text("↑\(weather.highC) ↓\(weather.lowC)").font(TFont.caption).foregroundStyle(Theme.textSecondary)
            }
        }
        .padding(.horizontal, 12).padding(.vertical, 8)
        .background(RoundedRectangle(cornerRadius: 18).fill(Theme.surface2))
        .overlay(RoundedRectangle(cornerRadius: 18).stroke(Theme.border2, lineWidth: 1))
        .shadow(color: .black.opacity(0.06), radius: 8, x: 0, y: 4)
    }
}

// MARK: - Empty state (SF-Symbol illustration + title + desc + optional CTA)

struct RSEmptyState: View {
    let systemImage: String
    // v2.1.0 (Codecheck A2): LocalizedStringKey, damit Leer-Zustände übersetzt werden.
    let title: LocalizedStringKey
    let descText: Text
    var ctaLabel: LocalizedStringKey? = nil
    var onCTA: (() -> Void)? = nil

    init(systemImage: String, title: LocalizedStringKey, desc: LocalizedStringKey,
         ctaLabel: LocalizedStringKey? = nil, onCTA: (() -> Void)? = nil) {
        self.systemImage = systemImage; self.title = title; self.descText = Text(desc)
        self.ctaLabel = ctaLabel; self.onCTA = onCTA
    }
    /// Für dynamische Beschreibungen (z. B. bereits übersetzte Fehlermeldungen).
    init(systemImage: String, title: LocalizedStringKey, verbatimDesc: String,
         ctaLabel: LocalizedStringKey? = nil, onCTA: (() -> Void)? = nil) {
        self.systemImage = systemImage; self.title = title; self.descText = Text(verbatim: verbatimDesc)
        self.ctaLabel = ctaLabel; self.onCTA = onCTA
    }

    var body: some View {
        VStack(spacing: 14) {
            Image(systemName: systemImage)
                .font(.system(size: 68))
                .foregroundStyle(Theme.yellow.gradient)
                .padding(.bottom, 2)
            Text(title).font(TFont.titleM).foregroundStyle(Theme.textPrimary)
            descText.font(TFont.bodyS).foregroundStyle(Theme.textSecondary)
                .multilineTextAlignment(.center)
                .frame(maxWidth: 260)
            if let label = ctaLabel {
                Button(label) { onCTA?() }
                    .font(TFont.bodyS.weight(.heavy))
                    .padding(.horizontal, 18).padding(.vertical, 10)
                    .foregroundStyle(.white)
                    .background(RoundedRectangle(cornerRadius: 12).fill(Theme.navy))
                    .shadow(color: Theme.navy.opacity(0.35), radius: 14, y: 8)
            }
        }
        .padding(.horizontal, Theme.Space.xxl).padding(.top, 40).padding(.bottom, 60)
        .frame(maxWidth: .infinity)
    }
}


// MARK: - Listenzeile (Richtung B)

/// Icon im Akzentblau, Text in Tinte — für Einstellungs- und Menüzeilen.
struct NSRowLabelStyle: LabelStyle {
    func makeBody(configuration: Configuration) -> some View {
        HStack(spacing: 14) {
            configuration.icon
                .foregroundStyle(Theme.cyan)
                .frame(width: 26)
            configuration.title
                .foregroundStyle(Theme.textPrimary)
        }
    }
}

extension LabelStyle where Self == NSRowLabelStyle {
    static var nsRow: NSRowLabelStyle { NSRowLabelStyle() }
}
