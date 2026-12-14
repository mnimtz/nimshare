# NimShare · Codecheck 14.12.2026

Stand: Branch `merge/redesign-ios-v2` (Server v1.12.24, iOS 2.0.8 Build 71). Drei Prüfungen parallel (Sicherheit, Server-Zustand, iOS/App Store) plus lokaler Test: Server mit leerer Datenbank und Azurite, API-Abläufe per Skript, iOS-App im Simulator (iOS 27.2) gegen den lokalen Server.

**Gesamturteil:** Die Grundsubstanz ist gut: Builds sauber, Zugriffsprüfungen an den meisten Stellen vorhanden, App ohne Store-Blocker, API kompatibel zur Live-App. Ernst sind: eine **in Produktion aktive Sicherheitslücke** (behoben in v1.12.24, noch nicht live), **.NET 8 ohne Support** samt 10 Paketen mit bekannten Lücken, ein Migrationsaufbau, der Neuinstallationen verhinderte, und **keine automatischen Tests**.

## Stand der Abarbeitung (14.12.2026, Server v1.12.25, iOS 2.1.0 Build 72)

Alles auf Branch `merge/redesign-ios-v2`, nicht gepusht. 34 automatische Tests grün, Build ohne Warnungen, keine Pakete mit bekannten Lücken, Server lokal gegen eine Kopie der Test-DB geprüft, iOS-Simulator-Build grün.

| # | Status |
|---|---|
| S1 | Behoben: unsichere Link-Schemata werden entfernt, CSP-Header |
| S2 | Behoben: Schlüssel nur nach bestätigter E-Mail (sonst 428) |
| S3 | Behoben: Sitzungs-Stempel in Cookie und JWT |
| S4 | Behoben: Kontosperre, Rate-Limit, 2FA-Versuchszähler |
| S5–S9 | Behoben |
| S10 | Behoben (Rate-Limit KI, Sperrstatus nur mit Leserecht, sichere ZIP-Namen, Feedback-Prüfung, Startwarnung ohne `PublicBaseUrl`, 403 statt 302) |
| Z1 | Behoben: .NET 10, Pakete aktuell, `NoWarn` entfernt |
| Z2 | Behoben: Basis-Migration `V212_Baseline`, Brücke für bestehende DBs. Alter Reparaturcode bleibt bis nach dem ersten Produktivlauf |
| Z3 | Behoben: ImageMagick-Grenzen global, Vorschaubilder über 80 MB übersprungen |
| Z4 | Behoben: Testprojekt, CI muss grün sein, Image-Build wartet auf Tests |
| Z5 | Teilweise: `Cache=Shared` entfernt; Deploy-Überlappung in Azure prüfen (Arbeitsbuch) |
| Z6, Z7 | Behoben: Backup und ZIP werden gestreamt |
| Z8 | Behoben: gemeinsamer Lösch-Dienst (auch Versionen, Links), Papierkorb-Frist 30 Tage |
| Z9 | Behoben: offene KI-Aufträge der letzten 7 Tage werden nach Neustart nachgeholt |
| Z10 | Behoben bis auf `Program.cs`-Größe (wird mit dem Reparaturcode kleiner). Dabei gefunden: Passwort-ändern-Seite war ohne Anmeldung erreichbar |
| A1–A5, A7, A8 | Behoben in iOS 2.1.0 |
| A6 | Teilweise: Datumsformate statisch; Dekodierung nicht verlagert |
| A9 | Teilweise: Manifest, Temp-Dateien, Region, README erledigt; kein Test-Target, `NimShareAPI.swift` weiter groß |

## Lokaler Test

| Ablauf | Ergebnis |
|---|---|
| Server-Start mit leerer DB | **Fehler** → behoben (v1.12.24) |
| Ersteinrichtung (erster Admin), Dashboard | ok |
| Login API (JWT), `/auth/me`, Bereiche | ok |
| Upload (SAS → Blob → complete) | ok nach Fix für lokale Entwicklung |
| `GET /api/v1/files/{id}` | **immer 500** → behoben |
| Freigabe-Link offen, Download, Limit 2 | ok (3. Download gesperrt) |
| Passwort-Link (falsch/richtig) | ok |
| Zweiter Benutzer: fremde Dateien/Links/Admin-API | abgewiesen, aber als 302 auf /login statt 403 |
| Zweiter Benutzer: fremde **Subdomain**-Links | **sichtbar** → behoben |
| iOS: Login, Start, Dateien, Vorschau, Meine Links | ok |

## Bereits behoben (lokal committet, nicht live)

- **v1.12.24 SECURITY:** `/api/v1/links`, `/api/v1/links/{id}/report`, `/links/{id}` und `/api/v1/upload-requests` lieferten fremde Subdomain-Links (Regression zu v1.12.21, damals nur im Web behoben). Betrifft jeden Nutzer der Store-App.
- **v1.12.24:** Neuinstallation startet wieder (Schema aus dem Modell bei komplett leerer DB).
- **v1.12.24:** `GET /api/v1/files/{id}` serialisierte das rohe Entity (500, Risiko Datenleck).
- **v1.12.24:** Lokale Entwicklung mit Azurite (`UseDevelopmentStorage=true`) signiert SAS korrekt.
- **iOS:** Debug-Builds dürfen gegen `http://localhost` testen.

## Offen: Sicherheit

| # | Prio | Befund | Ort |
|---|---|---|---|
| S1 | Hoch | Gespeichertes XSS: Markdown-Links `javascript:` in Link-/Upload-Nachrichten, keine CSP | `Services/SafeMarkdown.cs:20`, `ShareController.cs:899`, `UploadRequestPublicController.cs:234` |
| S2 | Hoch | Key-Store-Reveal gibt Lizenzschlüssel für beliebige eingetippte Kunden-E-Mail (auch nur Domain) heraus | `LinksController.cs:1025-1094` |
| S3 | Hoch | Deaktivieren, Rolle entziehen, Passwort ändern beenden keine Sitzungen (Cookie gleitend 30 Tage, JWT 30 Tage) | `ICurrentUserService.cs:23`, `Program.cs:86-130` |
| S4 | Hoch | Web-2FA ohne Versuchszähler, Login ohne Rate-Limit/Sperre | `AccountController.cs:75,110`, `AuthApiController.cs:40` |
| S5 | Mittel | E-Mail-Gate ersetzt das Passwort bei Seriennummer/Key-Reveal/Galerie-Upload | `LinksController.cs:930`, `ShareController.cs:1285` |
| S6 | Mittel | Leser kann öffentlichen Ordner per Selbstfreigabe privat schalten | `DirectSharesController.cs:199` |
| S7 | Mittel | Quota/Größenlimit beim Upload umgehbar (Größe nur beim Init geprüft) | `FilesController.cs:120`, `UploadRequestPublicController.cs:172`, `ShareController.cs:1242` |
| S8 | Mittel | Webhook-SSRF über Redirects | `WebhookDispatcher.cs:58` |
| S9 | Mittel | Entra-Auto-Linking über unverifizierte `preferred_username` | `ICurrentUserService.cs:50-63` |
| S10 | Niedrig | KI-Zusammenfassung anonym ohne Rate-Limit; Sperrstatus fremder Dateien abrufbar; Zip-Slip-Namen in Ordner-ZIPs; Feedback bei abgelaufenen Links; Host-Header in Reset-Mails ohne `PublicBaseUrl`; API-Forbid als 302 statt 403 | diverse |

## Offen: Server-Zustand

| # | Prio | Befund |
|---|---|---|
| Z1 | Hoch | **.NET 8 seit 10.11.2026 ohne Support.** Umstieg auf .NET 10 LTS (csproj, `global.json`, Dockerfile, CI). 10 Pakete mit Lücken (Magick.NET, MailKit/MimeKit, Microsoft.Identity.Web, ImageSharp über PdfSharpCore, SQLitePCLRaw, System.Security.Cryptography.Pkcs/Xml, Microsoft.Bcl.Memory); Warnungen dazu sind per `NoWarn` stummgeschaltet. |
| Z2 | Hoch | Migrationen in zwei Projekten, Modell-Snapshot veraltet (~V181), `DesignTimeDbContextFactory` zeigt aufs falsche Projekt. Neue Migrationen nicht sauber erzeugbar; EF 9+ verweigert den Start bei Modellabweichung. → Basis-Migration neu bündeln, ~1000 Zeilen Reparaturcode in `Program.cs` abbauen. |
| Z3 | Hoch | ImageMagick-Grenzen gelten nicht für den Vorschaubild-Worker (Speicherabsturz durch große Bilder möglich) |
| Z4 | Mittel | Keine Tests; CI nur auf `main`, `dotnet test` darf scheitern; Deploy wartet nicht auf CI |
| Z5 | Mittel | SQLite: `Cache=Shared` im Dockerfile, WAL auf Azure Files; Überlappung zweier Container beim Deploy vermeiden |
| Z6 | Mittel | Backup/Restore komplett im Arbeitsspeicher |
| Z7 | Mittel | Ordner-ZIP wird erst komplett gebaut → 230-s-Zeitlimit bei großen Ordnern |
| Z8 | Mittel | Endgültiges Löschen lässt Blobs alter Dateiversionen liegen; keine Papierkorb-Frist |
| Z9 | Mittel | KI-Warteschlange nur im Speicher, keine Wiederaufnahme nach Neustart |
| Z10 | Niedrig | 7 Build-Warnungen; `Program.cs` 1700 Zeilen; abgebrochene Uploads bleiben als „Pending“-Einträge; ausgeschöpfte Links zeigen in der App „Aktiv“; Doku veraltet (ROADMAP v1.9.0, README „35 Entitäten“ statt 44) |

## Offen: iOS / App Store

Kein Blocker für den nächsten Release. Die App unterstützt iPhone und iPad (iOS/iPadOS 17+); im Store zusätzlich als iPad-App auf Macs mit Apple-Chip (macOS 14+) und Apple Vision Pro. Keine eigene Mac-App (Catalyst aus).

| # | Prio | Befund |
|---|---|---|
| A1 | Hoch | Privacy-Manifest: ungefährer Standort fehlt (Wetter-Begrüßung), „Crash-Daten“ deklariert obwohl nicht erhoben; App-Store-Datenschutzangaben angleichen |
| A2 | Hoch | Übersetzungen lückenhaft: 19 Texte ohne en/fr/it/es/nl, ~45 Texte nicht im Katalog, 15 Fehlermeldungen nicht übersetzbar; Katalog wird nicht automatisch gepflegt (`SWIFT_EMIT_LOC_STRINGS`) |
| A3 | Mittel | Abgelaufenes Token (30 Tage) wird nur in 3 Ansichten erkannt; sonst „Not signed in.“ statt Abmeldung |
| A4 | Mittel | Offline-Start: angemeldet ohne Benutzerdaten bis zum nächsten Kaltstart |
| A5 | Mittel | App-Sperre (Face ID) baut die Oberfläche ab; Uploads brechen im Hintergrund ab |
| A6 | Mittel | JSON-Dekodierung auf dem Main-Thread, Datumsformatierer pro Feld neu |
| A7 | Mittel | Große Downloads (ZIP, PDFs) komplett im Arbeitsspeicher |
| A8 | Mittel | Swift 6: nur 1 Fehler (`FolderBrowserView.swift:935`) bis zur Umstellung |
| A9 | Niedrig | Privacy-Manifest überdeklariert (Boot-Zeit, Speicherplatz); Temp-Kopien ohne Schutzklasse; Entwicklungsregion uneinheitlich; `NimShareAPI.swift` 1890 Zeilen; kein Test-Target; `ios/README.md` veraltet |

## Empfohlene Reihenfolge

1. **Sicherheits-Hotfix live bringen** (v1.12.24: Subdomain-Leck). Nur Server, die Store-App profitiert ohne Update.
2. **Sicherheit S1 bis S4** (XSS, Key-Store, Sitzungen, Brute-Force) als nächster Server-Release.
3. **Fundament:** Tests + CI (Z4), Migrationen bündeln (Z2), dann **.NET 10 und Pakete** (Z1), Z3.
4. **iOS 2.1:** A1 bis A4, A8 (Swift 6), Übersetzungen, dann Store-Release.
5. Danach die mittleren Punkte.
