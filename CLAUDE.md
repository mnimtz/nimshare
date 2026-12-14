# NimShare · Regeln für jede Claude-Sitzung

NimShare ist **Produkt Nr. 3** (nach Nashira und Foliolux): selbst gehostetes Filesharing auf Azure (ASP.NET Core 10) plus native iOS-App im App Store. Gespräche, Doku und Commits auf Deutsch.

1. **Zuerst lesen:** [docs/Arbeitsbuch.md](docs/Arbeitsbuch.md) (aktueller Stand, Store-Versionen, Build-Nummern, Entscheidungen). Kennungen für Apple, Azure, GitHub und Domains: [docs/Zugaenge.md](docs/Zugaenge.md). Keine Geheimnisse (Passwörter, Tokens, `.p8`, Schlüssel, Connection-Strings) ins Projekt schreiben.
2. **Nach jedem Schritt nachtragen:** Stand und Entscheidungen (mit Datum) im Arbeitsbuch aktualisieren, im selben Commit wie die Änderung.

## Wichtig: `main` ist Produktion

- Jeder Push auf `main` baut über `.github/workflows/container.yml` ein Image nach `ghcr.io/mnimtz/nimshare`, und die Azure App Service zieht es: **Push auf `main` = Live-Deploy auf nimshare.com.** Nur nach ausdrücklichem OK des Nutzers pushen.
- Arbeit auf eigenen Branches, Zusammenführen über Pull Request.
- **Release = Merge + Versions-Tag:** Nach dem Merge den Merge-Commit auf `main` mit `vX.Y.Z` taggen (gleich `VERSION`) und den Tag pushen (`git tag v1.12.NN <merge-commit> && git push origin v1.12.NN`). Ohne Tag erkennt die Azure Web App die neue Version nicht. Tag nur nach ausdrücklichem OK des Nutzers; CI prüft, dass Tag und `VERSION` übereinstimmen.
- Es gibt nur noch einen Stand: Server **und** iOS-App liegen auf `main` (der frühere Branch `redesign/ios-mobile-v2` ist seit 14.12.2026 zusammengeführt).

## Versionen

- **Server:** `VERSION` (eine Zeile, ohne Zeilenumbruch) ist die einzige Quelle; jede Server-Änderung erhöht die Patch-Nummer. Commit-Stil: `v1.12.NN — Was sich ändert`.
- **iOS:** `MARKETING_VERSION` und `CURRENT_PROJECT_VERSION` in `ios/project.yml`. Jeder Upload braucht eine neue, höhere Build-Nummer als die letzte in App Store Connect (siehe Arbeitsbuch). Commit-Stil: `iOS 2.x.y (Build NN) — …`.

## Verbindliche Regeln

- **Sechs Sprachen (EFIGS+NL):** Deutsch, Englisch, Französisch, Italienisch, Spanisch, Niederländisch. Jeder neue oder geänderte Text in allen sechs Sprachen im selben Commit, im Web und in `ios/NimShare/Resources/Localizable.xcstrings`.
- **API-first:** Jede Funktion hat einen `/api/v1/*`-Endpunkt; Web-UI und iOS-App nutzen dieselben Endpunkte (Cookie oder JWT). Neue Funktionen für beide Seiten mitdenken.
- **Freigabe durch Apple mitdenken:** Bei iOS-Änderungen Abfragetexte in `Info.plist`/`project.yml` (alle Sprachen, 2.0.7 wurde wegen eines fehlenden `NSFaceIDUsageDescription`-Werts abgelehnt), `PrivacyInfo.xcprivacy`, App-Datenschutz in App Store Connect und Hinweise für die Prüfung prüfen.
- **Sicherheit:** Freigabe-Links, Passwörter, Berechtigungen und Subdomains sind sicherheitskritisch (siehe v1.12.21). Änderungen dort immer mit Prüfung, dass kein Nutzer fremde Daten sieht.
- **Rechtliche Seiten:** `/privacy`, `/support`, `/imprint` (`src/NimShare.Api/Views/Legal/`) bei neuen Datenflüssen (KI, Standort, Drittanbieter) nachziehen.

## Arbeitsweise

- **Server bauen:** `dotnet build NimShare.sln -c Release` (systemweites .NET 10 SDK, `global.json` verlangt 10.0.x). Der Build muss ohne Warnungen bleiben.
- **Tests:** `dotnet test tests/NimShare.Tests -c Release` (xUnit, je Test eine frische SQLite-DB, Blob-Speicher im Arbeitsspeicher). Läuft in CI vor jedem Image-Build; ein roter Test stoppt den Deploy. Sicherheitsrelevante Änderungen bekommen einen Test.
- **Migrationen:** nur in `src/NimShare.Core/Migrations` (Basis `V212_Baseline`). Neue Migration: `dotnet ef migrations add V2xx_Name --project src/NimShare.Core --startup-project src/NimShare.Api`.
- **Server lokal starten:** Launch-Konfiguration `nimshare-local` in `.claude/launch.json` (Port 5133), Details in [docs/DEV_SETUP.md](docs/DEV_SETUP.md).
- **iOS:** XcodeGen. Nach Änderungen an Dateien oder `ios/project.yml`: `cd ios && xcodegen generate`; `NimShare.xcodeproj` ist generiert und nicht im Git, nie von Hand bearbeiten. Team `KQGPPH4S33` ist in `project.yml` fest eingetragen.
- Der Projektordner liegt in iCloud Drive (Dokumente): Kopien wie `Info 2.plist` nie committen und vor `xcodegen generate` entfernen.
- Der alte Arbeitsordner `~/Documents/Claude/FileShare` ist überholt; nicht mehr darin arbeiten.
