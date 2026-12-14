# NimShare · Arbeitsbuch

## Aktueller Stand (14.12.2026)

| Bereich | Stand |
|---|---|
| Server live (nimshare.com) | **v1.12.22** |
| Server auf Branch `merge/redesign-ios-v2` | **v1.12.24** (Sicherheits-Hotfix, noch nicht auf `main`, noch nicht live) |
| iOS im App Store | **2.0.8 (Build 71)**, live seit 14.08.2026 |
| Nächste iOS-Build-Nummer | **72** |

## Wer arbeitet woran

| Aufgabe | Branch | Build-Nummern | Stand |
|---|---|---|---|
| Übernahme als Produkt 3, Redesign-Branch zusammenführen, Codecheck | `merge/redesign-ios-v2` | keine | Merge fertig, Codecheck und lokaler Test durch (siehe [Codecheck-2026-12-14.md](Codecheck-2026-12-14.md)), v1.12.24 wartet auf Freigabe zum Deploy |

## Entscheidungen

- **14.12.2026:** NimShare wird Produkt Nr. 3 und in `~/Documents/Claude/nimshare` weitergeführt (frischer Klon). Der alte Ordner `~/Documents/Claude/FileShare` ist überholt.
- **14.12.2026:** Der Branch `redesign/ios-mobile-v2` (Quelle der Store-Version 2.0.8) wird in `main` zusammengeführt. Danach gibt es nur noch einen gemeinsamen Stand für Server und iOS. Der Merge lief ohne Konflikte; aus dem Redesign kamen zwei kleine Server-Fixes für KI-Mailvorlagen (→ v1.12.23).

- **14.12.2026:** Codecheck: [Codecheck-2026-12-14.md](Codecheck-2026-12-14.md). Sicherheitslücke „fremde Subdomain-Links über API/iOS“ (Regression zu v1.12.21) gefunden und in v1.12.24 behoben. Neuinstallationen starteten nie (Migrationen in zwei Projekten) → Bootstrap für leere DB.

## Lokal testen

- Azurite: `npx azurite --location <ordner>` (Docker ist auf diesem Mac nicht installiert).
- Server: `ASPNETCORE_ENVIRONMENT=Development ConnectionStrings__Default="Data Source=<pfad>/nimshare.db" DataProtection__KeysPath=<pfad>/dp-keys ~/.dotnet/dotnet run --project src/NimShare.Api -c Release --no-launch-profile` (Port über `ASPNETCORE_URLS`). Leere DB → `/setup` legt den ersten Admin an.
- iOS-Simulator: Debug-Build akzeptiert `http://127.0.0.1:<port>` als Server. Texte lassen sich im Simulator nicht einfügen; Serveradresse notfalls direkt in `Library/Preferences/email.nimtz.nimshare.plist` des App-Containers setzen (`nimshare.serverURL`).

## Übergabe-Notizen

- Seit dem Abzweig des Redesign-Branchs (05.08.2026) kamen auf `main` nur Server-Änderungen (v1.11.82 bis v1.12.22), `ios/` blieb dort unverändert.
- [docs/ROADMAP.md](ROADMAP.md) steht noch auf v1.9.0 und muss nachgezogen werden.
- Im alten Ordner `FileShare` liegt der lokale Branch `claude/apple-health-azure-concept-9c751a` (38 Commits, nie gepusht), wahrscheinlich ein anderes Projekt. Vor einem Aufräumen von `FileShare` klären.
- Weitere Branches auf GitHub: `feat/ai-link-branding`, `feat/embedding-stats`, `fix/ki-reindex-crash`, `fix/reembed-stale-model`, `claude/*`; Status noch nicht geprüft.
