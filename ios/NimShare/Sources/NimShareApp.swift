import SwiftUI
import UIKit

@main
struct NimShareApp: App {
    @StateObject private var auth = AuthStore()

    var body: some Scene {
        WindowGroup {
            RootView()
                .environmentObject(auth)
                // v1.11.73 — Redesign-Pilot: globaler Tint auf Theme.cyan
                // (statt tungstenBlue) — matcht die Interaktions-Akzentfarbe,
                // die alle redesignten Screens für Buttons/Links/Toggles
                // benutzen (Theme.navy bleibt Icon-/Marken-Akzent).
                .tint(Theme.cyan)
        }
    }
}

/// v1.11.73 — Erscheinungsbild-Picker (Marcus's Wunsch, Teil der
/// Einstellungen-Neugestaltung). "system" folgt dem Geräte-Setting (kein
/// Override), "light"/"dark" erzwingen ein Schema app-weit.
enum AppearanceMode: String, CaseIterable, Identifiable {
    case system, light, dark
    var id: Self { self }
    var label: LocalizedStringKey {
        switch self {
        case .system: return "System"
        case .light: return "Hell"
        case .dark: return "Dunkel"
        }
    }
    var colorScheme: ColorScheme? {
        switch self {
        case .system: return nil
        case .light: return .light
        case .dark: return .dark
        }
    }
}

struct RootView: View {
    @EnvironmentObject var auth: AuthStore
    @Environment(\.scenePhase) private var scenePhase
    @AppStorage("appearance.mode") private var appearanceRaw: String = AppearanceMode.system.rawValue
    // v2.0.7 (Audit): Sichtschutz solange die Szene nicht aktiv ist — deckt den
    // App-Switcher-Snapshot ab, OHNE das Schloss zu armen (die Face-ID-System-UI
    // löst selbst .inactive aus, darum bleibt das Re-Lock weiter an .background).
    @State private var privacyShield = false
    @StateObject private var lockWindow = LockWindowController()
    // v2.1.0 (Codecheck): Sichtschutz als eigenes Fenster — ein Overlay der
    // Wurzel-View liegt UNTER Sheets/Alerts, deren Inhalte blieben im
    // App-Umschalter sichtbar.
    @StateObject private var shieldWindow = PrivacyShieldWindowController()

    private var shouldShield: Bool { privacyShield && auth.state == .signedIn && !auth.isLocked }

    private var shouldLock: Bool { auth.state == .signedIn && auth.isLocked }

    var body: some View {
        Group {
            switch auth.state {
            case .booting:
                ProgressView().task {
                    // v2.0.7 (Audit): alte Temp-Downloads beim Start abräumen
                    // (>24 h) — bisher gab es den in PrivacyInfo deklarierten
                    // Cleanup gar nicht; Dateien lagen bis zum iOS-Purge herum.
                    TmpFile.cleanupSweep()
                    await auth.bootstrap()
                }
            case .needsServer:
                ServerConfigView()
            case .needsLogin:
                if auth.pendingTotpChallenge != nil {
                    TotpChallengeView()
                } else {
                    LoginView()
                }
            case .signedIn:
                // v2.0.5: biometrisches App-Schloss (Variante A). isLocked wird
                // beim Bootstrap und beim Wechsel in den Hintergrund gesetzt.
                // v2.1.0 (Codecheck A5): MainTabView bleibt stehen (Navigation,
                // Sheets, Uploads überleben); der Sperr-Screen liegt in einem
                // eigenen Fenster darüber (LockWindowController). Nur falls kein
                // Fenster angelegt werden konnte, als Overlay hier.
                MainTabView()
                    .allowsHitTesting(!auth.isLocked)
                    .accessibilityHidden(auth.isLocked)
                    .overlay {
                        if auth.isLocked && lockWindow.presentationFailed {
                            LockScreenView()
                        } else if auth.isLocked && !lockWindow.isPresented {
                            // Deckt den einen Frame ab, bis das Sperr-Fenster steht.
                            Theme.bgGradient.ignoresSafeArea()
                        }
                    }
            }
        }
        .overlay {
            // Fallback, falls kein Sichtschutz-Fenster angelegt werden konnte.
            if shouldShield && shieldWindow.presentationFailed {
                PrivacyShieldView()
            }
        }
        .preferredColorScheme((AppearanceMode(rawValue: appearanceRaw) ?? .system).colorScheme)
        // Beim Wechsel in den Hintergrund sperren, damit beim nächsten Öffnen
        // wieder Biometrie verlangt wird. Nur .background (nicht .inactive) —
        // sonst würde die Face-ID-System-UI selbst ein Re-Lock auslösen.
        .onChange(of: scenePhase) { _, phase in
            withAnimation(.easeInOut(duration: 0.15)) { privacyShield = phase != .active }
            lockWindow.phase = phase
            if phase == .background { auth.lockIfEnabled() }
            // v2.1.0 (Codecheck A4): nach Offline-Start Benutzerdaten nachladen.
            if phase == .active { auth.refreshUserIfNeeded() }
        }
        .onAppear { lockWindow.phase = scenePhase }
        .onChange(of: shouldLock, initial: true) { _, locked in
            lockWindow.sync(locked: locked, auth: auth)
        }
        .onChange(of: shouldShield, initial: true) { _, shield in
            shieldWindow.sync(visible: shield)
        }
    }
}

/// v2.0.7 (Audit): Blur-Overlay für den App-Switcher — Dateinamen/Chat-Inhalte
/// sind sonst im Snapshot lesbar, selbst wenn das Face-ID-Schloss aktiv ist.
/// Bewusst ohne Text (keine Lokalisierung nötig), nur Marke auf Material.
struct PrivacyShieldView: View {
    var body: some View {
        ZStack {
            Rectangle().fill(.regularMaterial)
            Image(systemName: "lock.shield.fill")
                .font(.system(size: 56))
                .foregroundStyle(Theme.navy.opacity(0.55))
        }
        .ignoresSafeArea()
        .transition(.opacity)
    }
}

/// v2.1.0 (Codecheck): zeigt den Sichtschutz in einem eigenen Fenster über
/// ALLEM (auch Sheets, Alerts, Share-Sheet), solange die Szene nicht aktiv
/// ist — analog LockWindowController. Das Fenster wird nur sichtbar gemacht,
/// nicht zum Key-Window: Tastatur und Fokus bleiben im App-Fenster.
@MainActor
final class PrivacyShieldWindowController: ObservableObject {
    /// true nur, wenn keine Fenster-Szene gefunden wurde → RootView zeigt den
    /// Sichtschutz als Overlay.
    @Published private(set) var presentationFailed = false
    private var window: UIWindow?

    func sync(visible: Bool) {
        if visible { show() } else { hide() }
    }

    private func show() {
        guard window == nil else { return }
        let scenes = UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }
        guard let scene = scenes.first(where: { $0.activationState == .foregroundActive })
                ?? scenes.first(where: { $0.activationState == .foregroundInactive })
                ?? scenes.first(where: { $0.activationState == .background })
                ?? scenes.first else { presentationFailed = true; return }
        let host = UIHostingController(rootView: PrivacyShieldWindowRoot())
        host.view.backgroundColor = .clear
        let w = UIWindow(windowScene: scene)
        // Über dem Sperr-Fenster (.alert + 1) — beide zugleich schaden nicht.
        w.windowLevel = .alert + 2
        w.rootViewController = host
        w.isUserInteractionEnabled = false
        w.isHidden = false
        window = w
        presentationFailed = false
    }

    private func hide() {
        presentationFailed = false
        guard let w = window else { return }
        w.isHidden = true
        w.rootViewController = nil
        window = nil
    }
}

private struct PrivacyShieldWindowRoot: View {
    @AppStorage("appearance.mode") private var appearanceRaw: String = AppearanceMode.system.rawValue
    var body: some View {
        PrivacyShieldView()
            .preferredColorScheme((AppearanceMode(rawValue: appearanceRaw) ?? .system).colorScheme)
    }
}
