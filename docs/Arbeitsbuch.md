# NimShare · Arbeitsbuch

## Aktueller Stand (14.12.2026)

| Bereich | Stand |
|---|---|
| Server live (nimshare.com) | **v1.12.22** |
| Server auf Branch `merge/redesign-ios-v2` | v1.12.23 (noch nicht auf `main`, noch nicht live) |
| iOS im App Store | **2.0.8 (Build 71)**, live seit 14.08.2026 |
| Nächste iOS-Build-Nummer | **72** |

## Wer arbeitet woran

| Aufgabe | Branch | Build-Nummern | Stand |
|---|---|---|---|
| Übernahme als Produkt 3, Redesign-Branch zusammenführen | `merge/redesign-ios-v2` | keine | Merge fertig, Server und iOS bauen; wartet auf Push/PR |

## Entscheidungen

- **14.12.2026:** NimShare wird Produkt Nr. 3 und in `~/Documents/Claude/nimshare` weitergeführt (frischer Klon). Der alte Ordner `~/Documents/Claude/FileShare` ist überholt.
- **14.12.2026:** Der Branch `redesign/ios-mobile-v2` (Quelle der Store-Version 2.0.8) wird in `main` zusammengeführt. Danach gibt es nur noch einen gemeinsamen Stand für Server und iOS. Der Merge lief ohne Konflikte; aus dem Redesign kamen zwei kleine Server-Fixes für KI-Mailvorlagen (→ v1.12.23).

## Übergabe-Notizen

- Seit dem Abzweig des Redesign-Branchs (05.08.2026) kamen auf `main` nur Server-Änderungen (v1.11.82 bis v1.12.22), `ios/` blieb dort unverändert.
- [docs/ROADMAP.md](ROADMAP.md) steht noch auf v1.9.0 und muss nachgezogen werden.
- Im alten Ordner `FileShare` liegt der lokale Branch `claude/apple-health-azure-concept-9c751a` (38 Commits, nie gepusht), wahrscheinlich ein anderes Projekt. Vor einem Aufräumen von `FileShare` klären.
- Weitere Branches auf GitHub: `feat/ai-link-branding`, `feat/embedding-stats`, `fix/ki-reindex-crash`, `fix/reembed-stale-model`, `claude/*`; Status noch nicht geprüft.
