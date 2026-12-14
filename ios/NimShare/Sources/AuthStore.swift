import Foundation
import SwiftUI

enum AuthState {
    case booting
    case needsServer
    case needsLogin
    case signedIn
}

@MainActor
final class AuthStore: ObservableObject {
    @Published var state: AuthState = .booting
    @Published var user: UserDto?
    @Published var serverURL: URL?
    @Published var api: NimShareAPI?

    /// v2.0.5: Optionales biometrisches App-Schloss (Face ID / Touch ID).
    /// true = eine bestehende Sitzung ist gesperrt und muss vor Nutzung
    /// biometrisch entsperrt werden. Rein lokal, kein Server-Gegenpart.
    @Published var isLocked = false

    // v1.10.165: AI-Consent-Cache (Apple 5.1.1(i)). nil = noch nicht geladen,
    // false = User hat abgelehnt oder noch nie zugestimmt, true = zugestimmt.
    // Wird bei bootstrap + Login geladen und nach setAiConsent aktualisiert.
    @Published var aiConsented: Bool?
    @Published var aiProviderInfo: NimShareAPI.AiProviderInfo?

    /// Von Feature-Views vor jedem AI-Aufruf zu prüfen. true = geht schon, false = Sheet zeigen.
    var aiReady: Bool { aiConsented == true }

    /// v1.11.63: zentrale Admin-Prüfung statt des Inline-String-Vergleichs
    /// `auth.user?.role == "Admin"`, der bislang an mehreren Stellen dupliziert war.
    var isAdmin: Bool { user?.role == "Admin" }

    // v1.11.55: ProfileView's Toggle startet bei jedem Flip einen eigenen,
    // unabhängigen Task ohne Sequenzierung. Bei schnellem Doppel-Tap konnte
    // die ältere Server-Antwort NACH der neueren zurückkommen und
    // aiConsented auf den veralteten Wert zurücksetzen. Generation-Token:
    // nur die zuletzt gestartete Anfrage darf noch schreiben.
    private var aiConsentGeneration = 0

    /// Wird von AiConsentSheet aufgerufen mit true/false. Persistiert server-seitig.
    func setAiConsent(_ granted: Bool) async {
        guard let api else { return }
        aiConsentGeneration += 1
        let myGeneration = aiConsentGeneration
        do {
            let dto = try await api.setAiConsent(granted)
            guard myGeneration == aiConsentGeneration else { return }
            aiConsented = dto.consented
        } catch {
            // v1.10.171: Bei Netzwerk-Fehler den zuletzt bekannten Server-Zustand
            // NICHT überschreiben — sonst würde ein kurzer Netz-Aussetzer den
            // Consent-Flag lokal auf false flippen und den User re-nag'gen.
        }
    }

    func refreshAiConsent() async {
        guard let api else { return }
        async let consent = api.aiConsent()
        async let info = api.aiProviderInfo()
        // v1.10.171: nur überschreiben wenn wir eine echte Server-Antwort haben.
        // Bei Netz-Fehler bleibt der letzte bekannte Wert erhalten.
        if let c = try? await consent { aiConsented = c.consented }
        if let i = try? await info { aiProviderInfo = i }
    }

    /// v1.10.171: Server-403 „ai_consent_required" behandeln. AI-Views
    /// (Chat, Suche, Draft) rufen das im catch-Block, damit ein von einem
    /// zweiten Gerät widerrufener Consent hier lokal spiegelt und das
    /// Consent-Sheet automatisch aufgeht statt einer rohen 403-Fehlermeldung.
    func handleServerErrorForAiConsent(_ error: Error) -> Bool {
        // v1.11.55: die alte "http 403"-Substring-Prüfung matchte nie (Format von
        // String(describing:)) — damals wurde deshalb JEDER 403 zum Consent-Sheet.
        // v2.0.7 (Audit): das trappte bei echten 403ern (Rechte/WAF) in einer
        // Consent→Retry→Consent-Schleife. Jetzt wird der Body DIREKT aus dem
        // ApiError gezogen und nur der echte Server-Marker "ai_consent_required"
        // (AiConsentController.ErrorCode, garantiert im 403-Body) öffnet das Sheet.
        if case let .http(403, body) = error as? ApiError {
            if (body ?? "").contains("ai_consent_required") {
                aiConsented = false
                return true
            }
            return false // echter 403 → normale Fehlermeldung statt Consent-Loop
        }
        let s = String(describing: error).lowercased()
        if s.contains("ai_consent_required") {
            aiConsented = false
            return true
        }
        return false
    }

    private let defaults = UserDefaults.standard
    private let serverURLKey = "nimshare.serverURL"
    private let tokenKey = "nimshare.jwt"
    private let lastEmailKey = "nimshare.lastEmail"
    private let rememberKey = "nimshare.rememberCredentials"
    private let biometricLockKey = "nimshare.biometricLock"

    /// v1.10.59: Werksseitig eingestellte Standard-URL. Marcus's Vorgabe.
    /// User kann via "Server ändern" trotzdem umschalten wenn nötig.
    static let defaultServerURL = URL(string: "https://nimshare.com")!

    /// v1.10.59: letzter erfolgreicher Login — für "Email merken" auf der
    /// Login-Seite. Passwort läuft komplett über iOS Keychain-AutoFill
    /// (textContentType(.password)) — nie in UserDefaults gespeichert.
    var lastEmail: String? {
        get { defaults.string(forKey: lastEmailKey) }
        set {
            if let v = newValue, !v.isEmpty { defaults.set(v, forKey: lastEmailKey) }
            else { defaults.removeObject(forKey: lastEmailKey) }
        }
    }

    /// v1.10.63: Zustand des "Anmeldedaten merken"-Toggle. Default true —
    /// User erwartet dass App sich merkt. Bei false: kein lastEmail-Speichern.
    var rememberCredentials: Bool {
        get { defaults.object(forKey: rememberKey) as? Bool ?? true }
        set { defaults.set(newValue, forKey: rememberKey) }
    }

    /// v2.0.5: Nutzer-Opt-in für das biometrische App-Schloss. Default false.
    var biometricLockEnabled: Bool {
        get { defaults.bool(forKey: biometricLockKey) }
        set { defaults.set(newValue, forKey: biometricLockKey) }
    }

    /// Sperrt eine bestehende Sitzung, wenn das Schloss aktiviert ist
    /// (App-Start / Rückkehr aus dem Hintergrund).
    /// v2.0.7 (Audit): Gate auf canAuthenticate (Biometrie ODER Passcode) statt
    /// nur Biometrie — sonst deaktivierte ein Face-ID-Lockout (5 Fehlversuche,
    /// bewusst provozierbar) das Schloss komplett, obwohl der Unlock-Pfad den
    /// Passcode-Fallback beherrscht.
    func lockIfEnabled() {
        guard state == .signedIn, biometricLockEnabled, BiometricAuth.canAuthenticate else { return }
        isLocked = true
    }

    /// Führt die Biometrie aus; bei Erfolg wird entsperrt. true = entsperrt.
    func unlock() async -> Bool {
        let ok = await BiometricAuth.authenticate(reason: String(localized: "NimShare entsperren"))
        if ok { isLocked = false }
        return ok
    }

    func bootstrap() async {
        // v1.10.59: Wenn kein Server konfiguriert ist, den default nutzen
        // statt auf einen expliziten Setup-Screen zu warten. Marcus's
        // Wunsch: direkt auf Login-Screen landen mit Server bereits gesetzt.
        #if DEBUG
        // Nur Debug-Builds (Simulator-Prüfung, 14.12.2026): Server und Test-Zugang
        // über Startvariablen (`SIMCTL_CHILD_NIMSHARE_DEBUG_*`), weil der Simulator
        // hier keine Texteingabe annimmt. In Release-Builds nicht enthalten.
        let env = ProcessInfo.processInfo.environment
        if let s = env["NIMSHARE_DEBUG_SERVER"], URL(string: s) != nil {
            defaults.set(s, forKey: serverURLKey)
        }
        #endif
        let raw = defaults.string(forKey: serverURLKey)
        let url = raw.flatMap(URL.init(string:)) ?? Self.defaultServerURL
        // Falls es der default ist und noch nicht persistiert, direkt
        // speichern — damit "Change server" ihn korrekt wieder anzeigt.
        if raw == nil {
            defaults.set(url.absoluteString, forKey: serverURLKey)
        }
        serverURL = url
        let token = Keychain.get(tokenKey)
        api = makeAPI(baseURL: url, token: token)
        if token != nil, let api = api {
            do {
                let me = try await api.me()
                user = me
                state = .signedIn
                lockIfEnabled()
                Task { await refreshAiConsent() }
                return
            } catch ApiError.notAuthorized {
                // v1.10.79: NUR bei echtem 401 den Token wegwerfen. Vorher
                // haben transiente Netzwerkfehler (DNS, 5xx, Server down)
                // die Session komplett gekillt — User musste beim nächsten
                // Launch neu einloggen ohne dass es einen Auth-Grund gab.
                Keychain.remove(forKey: tokenKey)
                api.setToken(nil)
                state = .needsLogin
                return
            } catch {
                // Netzwerkfehler / Server down → wir GLAUBEN dem lokalen
                // Token und tun so als wären wir signedIn. Beim nächsten
                // API-Call kommt der echte Auth-Check.
                state = .signedIn
                lockIfEnabled()
                return
            }
        }
        #if DEBUG
        if let e = env["NIMSHARE_DEBUG_EMAIL"], let pw = env["NIMSHARE_DEBUG_PASSWORD"] {
            if (try? await login(email: e, password: pw)) != nil, state == .signedIn { return }
        }
        #endif
        state = .needsLogin
    }

    /// v2.1.0 (Codecheck A3/A4): baut den API-Client und hängt die zentralen
    /// Hooks an — 401 meldet ab, ein Erfolg lädt ggf. fehlende Benutzerdaten.
    private func makeAPI(baseURL: URL, token: String? = nil) -> NimShareAPI {
        let a = NimShareAPI(baseURL: baseURL, token: token)
        a.onUnauthorized = { [weak self] in self?.handleUnauthorized() }
        a.onAuthorizedSuccess = { [weak self] in self?.refreshUserIfNeeded() }
        return a
    }

    /// v2.1.0 (Codecheck A3): abgelaufenes/widerrufenes Token (30 Tage) → zentral
    /// abmelden statt „Not signed in." in jeder Ansicht. Während des Bootstraps
    /// (.booting) entscheidet bootstrap() selbst.
    private func handleUnauthorized() {
        guard state == .signedIn else { return }
        signOut()
    }

    private var refreshingUser = false

    /// v2.1.0 (Codecheck A4): Offline-Start lässt `user` leer (Token wird
    /// vertraut). Sobald der Server wieder erreichbar ist — Rückkehr in den
    /// Vordergrund oder irgendeine erfolgreiche Antwort — Benutzerdaten und
    /// KI-Zustimmung nachladen, statt bis zum nächsten Kaltstart zu warten.
    func refreshUserIfNeeded() {
        guard state == .signedIn, user == nil, !refreshingUser, let api else { return }
        refreshingUser = true
        Task {
            defer { refreshingUser = false }
            guard let me = try? await api.me() else { return }
            guard state == .signedIn else { return }
            user = me
            await refreshAiConsent()
        }
    }

    func setServer(_ url: URL) {
        serverURL = url
        defaults.set(url.absoluteString, forKey: serverURLKey)
        api = makeAPI(baseURL: url)
        state = .needsLogin
    }

    /// Returned by `login` when the server demanded a TOTP code. The caller
    /// shows the 2FA challenge screen and eventually calls `completeTotpLogin`.
    @Published var pendingTotpChallenge: String?

    /// v2.1.0 (Codecheck): Hinweis, den LoginView beim Erscheinen einmal zeigt
    /// (z. B. nach verbrauchter 2FA-Challenge).
    @Published var loginNotice: String?

    func login(email: String, password: String) async throws {
        guard let api else { throw ApiError.network(String(localized: "Kein Server konfiguriert.")) }
        let result = try await api.login(email: email, password: password)
        switch result {
        case .success(let resp):
            // v1.11.55: nicht mehr blind auf "signedIn" gehen, wenn der Token
            // gar nicht im Keychain landet — sonst wirkt der Login erfolgreich,
            // ist aber beim nächsten App-Start spurlos wieder ausgeloggt.
            guard Keychain.set(resp.token, forKey: tokenKey) else {
                throw ApiError.network(String(localized: "Die Sitzung konnte nicht sicher gespeichert werden. Bitte erneut versuchen."))
            }
            api.setToken(resp.token)
            user = resp.user
            if rememberCredentials { lastEmail = email }
            state = .signedIn
            Task { await refreshAiConsent() }
        case .totpRequired(let challenge):
            pendingTotpChallenge = challenge
            // v1.10.149: lastEmail NICHT während der 2FA-Zwischenstufe schreiben —
            // LoginView.doLogin() cleanup läuft nur, wenn login() ohne 2FA
            // zurückkehrt. Bei „Anmeldedaten merken=aus" wurde die Email trotzdem
            // in UserDefaults persistiert. Erst nach erfolgreichem TOTP setzen.
        }
    }

    func completeTotpLogin(code: String) async throws {
        guard let api, let ch = pendingTotpChallenge else { throw ApiError.network(String(localized: "Die Anmeldung ist abgelaufen. Bitte erneut anmelden.")) }
        let resp: LoginResponse
        do {
            resp = try await api.loginTotp(challengeToken: ch, code: code)
        } catch ApiError.invalidCredentials {
            // v2.1.0 (Codecheck): der Server verbraucht die Challenge schon beim
            // ersten Versuch (TotpChallengeStore.Consume) — jeder weitere Code
            // liefe ins Leere. Challenge verwerfen, zurück zur Anmeldung.
            let msg = String(localized: "Code falsch oder abgelaufen. Bitte erneut anmelden.")
            loginNotice = msg
            pendingTotpChallenge = nil
            throw ApiError.invalidCredentials(msg)
        }
        guard Keychain.set(resp.token, forKey: tokenKey) else {
            throw ApiError.network(String(localized: "Die Sitzung konnte nicht sicher gespeichert werden. Bitte erneut versuchen."))
        }
        api.setToken(resp.token)
        user = resp.user
        // v1.10.149: erst hier persistieren — respektiert rememberCredentials.
        if rememberCredentials { lastEmail = resp.user.email }
        pendingTotpChallenge = nil
        state = .signedIn
        Task { await refreshAiConsent() }
    }

    func cancelTotpChallenge() {
        pendingTotpChallenge = nil
        loginNotice = nil
    }

    func signOut() {
        Keychain.remove(forKey: tokenKey)
        api?.setToken(nil)
        user = nil
        isLocked = false
        // v2.1.0 (Codecheck): sitzungsbezogene Zustände zurücksetzen — sonst
        // erbt ein anderes Konto am selben Gerät KI-Zustimmung/-Anbieter.
        aiConsented = nil
        aiProviderInfo = nil
        pendingTotpChallenge = nil
        state = .needsLogin
        // v2.0.7 (Audit): heruntergeladene Previews/ZIPs dürfen den Logout
        // nicht überleben — komplettes nimshare-tmp wegräumen.
        TmpFile.cleanupAll()
        // v2.1.0 (Codecheck): zurückgestelltes Share-Sheet, HTTP-Cache und
        // Vorschaubilder der alten Sitzung verwerfen.
        TmpFile.discardPendingShareSheet()
        URLCache.shared.removeAllCachedResponses()
        Task { await ThumbLoader.shared.clear() }
    }

    func changeServer() {
        signOut()
        defaults.removeObject(forKey: serverURLKey)
        // v1.10.59: NICHT auf nil setzen — wir gehen sofort auf den
        // Default-Server zurück und lassen den User via ServerConfig-Sheet
        // ändern. Damit bleibt die App IMMER in einem funktionierenden Zustand.
        serverURL = Self.defaultServerURL
        api = makeAPI(baseURL: Self.defaultServerURL)
        state = .needsLogin
    }
}
