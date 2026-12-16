# NimShare · Arbeitsbuch

## Aktueller Stand (14.12.2026)

| Bereich | Stand |
|---|---|
| Server live (nimshare.com) | **v1.12.29** auf .NET 10, v1.12.30 getaggt (wird nach Neustart der Azure Web App live) (Notfall: Image `1.12.22`, Branch `notfall/v1.12.22`) |
| Server auf `main` | **v1.12.30** getaggt (v1.12.29 Design Richtung B, v1.12.30 Arbeitsoberfläche Business-Stil, Tungsten-Verweise entfernt) |
| iOS im App Store | **2.0.8 (Build 71)**, live seit 14.08.2026 |
| iOS auf `main` | **2.1.0 (Build 72)**, am 14.12.2026 zu App Store Connect hochgeladen (TestFlight), noch nicht eingereicht |
| iOS auf `design/ios-app` | **2.1.0 (Build 73)**: Design Richtung B in der App, Codecheck 3; am 14.12.2026 zu App Store Connect hochgeladen (TestFlight, verarbeitet), noch nicht eingereicht |
| Nächste iOS-Build-Nummer | **74** (73 vergeben an `design/ios-app`) |
| Tests | 44 automatische Tests (`tests/NimShare.Tests`), alle grün; Build ohne Warnungen |

## Wer arbeitet woran

| Aufgabe | Branch | Build-Nummern | Stand |
|---|---|---|---|
| Übernahme, Codecheck, .NET 10 | `main` (PR #6) | 72 (reserviert für iOS 2.1.0) | Live als v1.12.25. |
| pdf.js lokal und aktuell | `main` (PR #7) | – | v1.12.26 gemergt und getaggt. |
| Pflege: BCrypt, MailKit 5, GitHub Actions | `main` (PR #8) | – | v1.12.27 gemergt und getaggt. |
| Codecheck 2: Fixes Server und iOS | `main` (PR #9) | 72 (unverändert) | v1.12.28 gemergt, getaggt, live. |
| Neues Design (Richtung B) | `main` (PR #10, #11) | 72 hochgeladen | v1.12.29 live, v1.12.30 getaggt. iOS 2.1.0 (Build 72) in TestFlight. |
| iOS-App im Design Richtung B, Codecheck 3 | `design/ios-app` (PR #12) | 73 hochgeladen | Fertig, Build ohne Warnungen, im Simulator (iPhone, iPad, hell/dunkel) gesichtet. |

## Entscheidungen

- **14.12.2026:** NimShare wird Produkt Nr. 3 und in `~/Documents/Claude/nimshare` weitergeführt (frischer Klon). Der alte Ordner `~/Documents/Claude/FileShare` ist überholt.
- **14.12.2026:** Der Branch `redesign/ios-mobile-v2` (Quelle der Store-Version 2.0.8) wird in `main` zusammengeführt. Danach gibt es nur noch einen gemeinsamen Stand für Server und iOS. Der Merge lief ohne Konflikte; aus dem Redesign kamen zwei kleine Server-Fixes für KI-Mailvorlagen (→ v1.12.23).

- **14.12.2026:** Codecheck: [Codecheck-2026-12-14.md](Codecheck-2026-12-14.md). Sicherheitslücke „fremde Subdomain-Links über API/iOS“ (Regression zu v1.12.21) gefunden und in v1.12.24 behoben. Neuinstallationen starteten nie (Migrationen in zwei Projekten) → Bootstrap für leere DB.

- **14.12.2026:** Umstieg auf **.NET 10 LTS**, alle Pakete aktuell, keine bekannten Paket-Lücken mehr. PdfSharpCore durch PDFsharp 6 ersetzt (zog das verwundbare ImageSharp 1.0 mit).
- **14.12.2026:** Migrationen zu **einer Basis-Migration `V212_Baseline`** in `NimShare.Core` gebündelt. Bestehende Datenbanken werden beim Start geprüft (Tabellen/Spalten gegen das Modell) und nur gestempelt, nicht neu angelegt. Der alte Reparaturcode in `Program.cs` bleibt, bis Produktion einmal mit der Basis-Migration gelaufen ist; danach in einem eigenen Schritt entfernen.
- **14.12.2026:** Sitzungen werden widerrufen, wenn Passwort, Rolle oder Aktiv-Status sich ändern (Stempel im Cookie/JWT, 30 s Cache).
- **14.12.2026:** Kontosperre nach **10 Fehlversuchen in 15 Minuten** (im Speicher, pro Instanz); Rate-Limit 20 Anmeldeversuche pro Minute und IP; Web-2FA nach 5 falschen Codes zurück zur Anmeldung.
- **14.12.2026:** Key-Store-Schlüssel werden nur noch nach **bestätigter E-Mail** des Besuchers herausgegeben (Link mit E-Mail-Prüfung). Ohne Bestätigung antwortet der Server mit 428 und die Seite erklärt das.
- **14.12.2026:** SQLite bleibt im **WAL-Modus** (nur `Cache=Shared` entfernt). Risiko: zwei Container gleichzeitig auf derselben DB in Azure Files während eines Deploys.
- **14.12.2026:** Papierkorb wird nach **30 Tagen** automatisch geleert (`Trash__RetentionDays`, 0 = aus), abgebrochene Uploads nach 24 Stunden. Signatur-Dokumente werden nie endgültig gelöscht.
- **14.12.2026:** pdf.js kam von cdnjs in **4.0.379** (CVE-2024-4367: Code-Ausführung über präparierte PDFs, betrifft die öffentliche Unterschreiben-Seite) und ohne Prüfsumme. Jetzt **4.10.38 lokal** unter `wwwroot/lib/pdfjs` (aus npm `pdfjs-dist`, Integrität geprüft), `isEvalSupported: false`. Test `StaticAssetTests` verbietet Skripte von fremden Servern in den Views. Bei .NET 10 LTS bleiben (.NET 11 ist kürzer unterstützt).
- **14.12.2026:** **PDFsharp bleibt auf 6.2.4.** Ab 6.5.0 steht PDFsharp unter **AGPL-3.0** statt MIT und prüft zur Laufzeit eine Lizenz (`PdfSharpLicenseException`, im Test aufgefallen). Nicht ohne Lizenzklärung anheben.
- **14.12.2026:** **MailKit 5.1.0** (ohne BouncyCastle-Abhängigkeit): nur `using MailKit;` nötig. Versand mit STARTTLS und Anmeldung gegen einen lokalen Testserver geprüft. Adressen ohne Domain werden jetzt abgelehnt (landet wie bisher im Fehler-Log des Versands).
- **14.12.2026:** Codecheck 2: [Codecheck-2026-12-14-2.md](Codecheck-2026-12-14-2.md). Wichtigste Funde: Kontolöschung scheiterte (auch Admin-Löschen), fremde Links auf öffentliche Ziele sichtbar, Album-Uploads in Ordner ohne Schreibrecht, gespeichertes XSS im KI-Chat, Signaturvorgänge nach Weiterleitung nie abgeschlossen. Behoben in v1.12.28. Offen und bewusst verschoben: kurze Upload-SAS (S2), Hash der Signatur-Quelle (S6), Entra-Mandant prüfen (S9), Link-Passwort-Zähler (S11), Versions-Aufbewahrung (B9).
- **14.12.2026:** Während eine Signaturanfrage läuft oder abgeschlossen ist, nimmt die Quelldatei **keine neuen Versionen** an (409). Finalisierung läuft je Vorgang nur einmal gleichzeitig (Sperre im Speicher, eine Instanz).
- **14.12.2026:** Neues Design: **Richtung B „Kettenglied“** (Blau, zwei Glieder ohne Wolke). Akzent `#1f5fd6`, Nacht `#0b2552`, Eis `#7fc0ff`, Papier `#f5f7fb`, Systemschrift statt Red Hat Display. Gewählt aus drei Richtungen (A Jade, B Blau, C Siegel), Entwürfe: https://claude.ai/artifact/HNVpnitHjm7tgWajVCawws. Dateien in `docs/design/richtung-b/`. Mac-Ansicht braucht Mac Catalyst (heute aus), eigener Schritt.
- **14.12.2026:** Umsetzung Richtung B (v1.12.29): `site.css` behält die Variablennamen `--tw-*`, nur die Werte sind neu (Views und JS lesen sie). Hauptknopf jetzt Akzent statt des alten Gelbs; schräge Balken des alten Designs entfernt. **Externe Schrift (fonts.bunny.net) entfällt**, Systemschrift im Web und in der App (Red Hat Display/Mono aus dem App-Bundle entfernt). Standardfarbe der Freigabeseiten ohne eigenes Branding: Akzent `#1f5fd6`. iPad: Tabs werden ab iOS 18 zur Seitenleiste (`.sidebarAdaptable`). Gelb bleibt nur als Signal (Signaturfelder, Warnungen, Favoriten).
- **14.12.2026:** Arbeitsoberfläche nach Rückmeldung („sieht immer noch sehr gleich aus“) wirklich umgebaut (v1.12.30): Seitenleiste hell (`#eef2f9`) mit eigenen Linien-Icons (`_AppShell.cshtml`, `Ic()`), aktiver Eintrag als weiße Karte; Kennzahlen mit Icon-Kachel; Tabellenköpfe ohne Grau und Großbuchstaben; `.btn-secondary` tonal blau statt Nachtblau; Emojis aus Überschriften (63 Stellen) und aus der Dateiablage (Werkzeugleiste, Ordner, Baum) entfernt. Mobile Kopfzeile hell. Zweiter Durchgang (gleiche Version): gemeinsame Icon-Sammlung `NimIcons.cs` (Razor `@NimIcons.Svg("trash")`, JS `NI.trash` aus `_Layout.cshtml`) – Emojis in Knöpfen, Leerzuständen, Ereignis-/Audit-Listen, Geräte-Icons und 20 Übersetzungstexten (alle sechs Sprachen) ersetzt; vom Nutzer gewählte Ordner-/Bookmark-Emojis bleiben. Zeitangaben lesbar (`UiFormat.When`: Europe/Berlin, kurzes Datum in Oberflächensprache) statt ISO. Dialoge, Tabellen und Hinweis-Kästen vereinheitlicht.
- **14.12.2026:** Alle Verweise auf Tungsten/Printix aus Code, Doku, Platzhaltern und Übersetzungen entfernt (NimShare ist privat entstanden und hat ein eigenes Design). README-Abschnitt „Tungsten-branded UI“ und Markenhinweis ersetzt, `docs/CONCEPT.md` neu formuliert, ungenutzter Text `landing.brand_note` gelöscht, iOS `Theme.tungstenBlue/.tungstenDark` → `brandBlue/brandNavy`. GitHub-Thema `tungsten` entfernt. Die Git-Historie enthält die alten Stände weiterhin.
- **14.12.2026:** iOS-Uploads laufen jetzt per App-Store-Connect-API-Schlüssel des Teams (derselbe wie bei Pulse, Schlüssel-ID `55YP9LH5AT`, Datei nur lokal unter `~/.appstoreconnect/private_keys/`): `ASC_KEY_ID=… ASC_ISSUER_ID=… tools/release/testflight.sh`. Erster Upload: 2.1.0 (Build 72). Die App-Datenschutzangaben in App Store Connect haben keine API, die gehen nur über die Webseite. Store-Eintrag hat nur die Sprachen en-US und de-DE, die App selbst sechs.
- **14.12.2026:** iOS 2.1.0 (Build 72): Swift 6, Lokalisierung vollständig, zentrale Abmeldung bei abgelaufenem Token, Sperrbildschirm in eigenem Fenster, ungefährer Standort im Datenschutz-Manifest.
- **14.12.2026:** iOS 2.1.0 (Build 73), Design Richtung B in der App: keine Emojis mehr in der Oberfläche (SF Symbols statt Emoji, Schlüssel in `Localizable.xcstrings` in allen sechs Sprachen umbenannt), Kacheln und Listen-Icons einheitlich im Akzentblau (`.labelStyle(.nsRow)`), Avatar-Farben nur noch Blautöne, „Gelb“ als gedecktes Bernstein, App-Icon mit dunkler und getönter Variante (iOS 18+). Begrüssung ohne 👋. Nur im Debug-Build: Server und Anmeldung per Startvariablen `NIMSHARE_DEBUG_*` für Sichtprüfungen im Simulator (im Release-Build nachweislich nicht enthalten).
- **14.12.2026:** Codecheck 3 (iOS): behoben H1 Absturz bei „Bild/Video sichern“ im Teilen-Menü (`NSPhotoLibraryAddUsageDescription` in sechs Sprachen, betraf schon 2.0.8), M2 „+“ in Query-Parametern (Ordner „Q1+Q2“, E-Mails mit „+“), M3 API-Antworten landeten im HTTP-Plattencache (eigene `URLSession` ohne Cache), N5 Fehler beim Platzieren von Signaturfeldern werden angezeigt, N8 Rückfrage vor „Server ändern“, N9 Rückfrage vor endgültigem Löschen im Papierkorb, N10 Wochentage und „(unbenannt)“ lokalisiert. Offen (niedrig): N4 Uploads überleben Abmelden, N6 Speicherfehler der KI-Zustimmung still, N7 Profilbild ohne Token, restliche englische Technikmeldungen; serverseitig `Cache-Control: no-store` für `/api/v1/*` als Ergänzung zu M3.
- **15.12.2026:** v1.12.31 (Korrektur): Seit v1.12.25 startete bei Freigabelinks kein Download mehr. Der Download-Knopf schickt ein Formular, der Server leitet auf die SAS-Adresse im Blob-Speicher weiter, und Browser wenden die CSP-Regel `form-action` auch auf dieses Weiterleitungsziel an. Der Host des Blob-Speichers steht jetzt in `form-action` (aus dem konfigurierten Speicher ermittelt); Test `CSP_erlaubt_Weiterleitung_von_Formular_Downloads_in_den_Blob_Speicher`.

- **16.12.2026:** v1.12.32 (Korrektur): In der Ablage fehlten seit v1.12.30 in der Zeilenleiste die Knöpfe mit den neuen Linien-Symbolen (Freigabelink, Berechtigungen, Löschen); nur die Emoji-Knöpfe waren noch zu sehen, Teilen ging nur noch per Rechtsklick. Ursache: die globale Regel `svg { max-width: 100%; height: auto }` liess die Symbole in den schrumpfenden Knöpfen auf 0 px fallen. Jetzt `svg.ni, svg.fm-svg { max-width: none }` und die Zeilenknöpfe schrumpfen nicht mehr. Rechte und Server waren nicht betroffen. `VERSION` steht damit wieder richtig (1.12.31 war ohne Anhebung live gegangen).

## Vor dem Deploy (Aufgaben für Marcus)

- **Azure App Settings:** `App__PublicBaseUrl=https://nimshare.com` setzen (sonst folgen Links in E-Mails dem Host-Header; der Server warnt beim Start).
- **Deploy-Überlappung:** In der App Service prüfen, dass beim Image-Wechsel nicht zwei Container gleichzeitig auf die SQLite-DB schreiben (WAL auf Azure Files).
- **Release:** PR zusammenführen, dann Merge-Commit mit `v1.12.25` taggen und den Tag pushen; erst damit zieht die Azure Web App die neue Version.
- **Nach dem Deploy:** Log auf „V212_Baseline gestempelt“ und `/health` prüfen; meldet der Start fehlende Spalten, Startzustand im Admin-Bereich ansehen.
- **App Store Connect vor iOS 2.1.0:** App-Datenschutz anpassen: „Ungefährer Standort“ (App-Funktion, nicht verknüpft, kein Tracking) hinzufügen, „Absturzdaten“ entfernen.

## Lokal testen

- Azurite: `npx azurite --location <ordner>` (Docker ist auf diesem Mac nicht installiert).
- Tests: `dotnet test tests/NimShare.Tests -c Release`.
- Server: `ASPNETCORE_ENVIRONMENT=Development ConnectionStrings__Default="Data Source=<pfad>/nimshare.db" DataProtection__KeysPath=<pfad>/dp-keys dotnet run --project src/NimShare.Api -c Release --no-launch-profile` (Port über `ASPNETCORE_URLS`). Leere DB → `/setup` legt den ersten Admin an.
- iOS-Simulator: Debug-Build akzeptiert `http://127.0.0.1:<port>` als Server. Texte lassen sich im Simulator nicht einfügen; Serveradresse notfalls direkt in `Library/Preferences/email.nimtz.nimshare.plist` des App-Containers setzen (`nimshare.serverURL`).

## Übergabe-Notizen

- Seit dem Abzweig des Redesign-Branchs (05.08.2026) kamen auf `main` nur Server-Änderungen (v1.11.82 bis v1.12.22), `ios/` blieb dort unverändert.
- [docs/ROADMAP.md](ROADMAP.md): Meilensteine stammen aus v1.9.0 und sind noch nicht neu bewertet (Hinweis oben in der Datei).
- Docker ist lokal nicht installiert; das Image wird erst in CI gebaut (Job `docker` beim Pull Request, `container.yml` nach Tests).
- Im alten Ordner `FileShare` liegt der lokale Branch `claude/apple-health-azure-concept-9c751a` (38 Commits, nie gepusht), wahrscheinlich ein anderes Projekt. Vor einem Aufräumen von `FileShare` klären.
- Weitere Branches auf GitHub: `feat/ai-link-branding`, `feat/embedding-stats`, `fix/ki-reindex-crash`, `fix/reembed-stale-model`, `claude/*`; Status noch nicht geprüft.
