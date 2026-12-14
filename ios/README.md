# NimShare iOS

Native SwiftUI-App für einen selbst gehosteten NimShare-Server (App Store: Bundle `email.nimtz.nimshare`).
iPhone und iPad, iOS/iPadOS 17+. Version und Build-Nummer stehen in `project.yml`
(`MARKETING_VERSION`, `CURRENT_PROJECT_VERSION`).

## Funktionen

- **Anmeldung** mit E-Mail und Passwort (JWT im Schlüsselbund), optional TOTP-Zwei-Faktor, Passwort zurücksetzen.
  Serveradresse einstellbar (Standard `https://nimshare.com`).
- **Dateien**: persönliche, öffentliche und Gruppen-Bibliotheken, Ordner, Uploads aus der Dateien-App,
  Verschieben, Kopieren, Umbenennen, Mehrfachauswahl (Löschen, ZIP-Download), Versionen, Papierkorb, Favoriten, KI-Tags.
- **Vorschau**: QuickLook für PDFs, Bilder, Office-Dokumente, Videos.
- **Teilen**: Freigabe-Links (Passwort, Ablauf, Download-Limit, QR-Code, E-Mail), Upload-Anfragen,
  direkte Freigaben und Berechtigungen, Link-Berichte.
- **Signaturen**: Signaturanfragen anlegen, Felder im PDF platzieren, Erinnerungen, signiertes PDF und Audit-Bericht.
- **Key-Store**: Kunden, Lizenz-Pool, Dokumentationslinks.
- **KI** (braucht einen KI-Anbieter auf dem Server und die Zustimmung des Nutzers): semantische Suche, Chat mit
  Quellenangaben, Begrüßung mit optionalem Wetter über den ungefähren Standort.
- **Admin**: Benutzerverwaltung und Einladungen.
- **App-Sperre mit Face ID / Touch ID** (optional), Sichtschutz im App-Umschalter.
- **Sechs Sprachen**: Deutsch (Quelle), Englisch, Französisch, Italienisch, Spanisch, Niederländisch —
  `NimShare/Resources/Localizable.xcstrings` und `InfoPlist.xcstrings`.

## Voraussetzungen

- Xcode 27 (Swift-6-Sprachmodus), Deployment-Ziel iOS 17
- [XcodeGen](https://github.com/yonaskolb/XcodeGen) — `brew install xcodegen`
- Ein NimShare-Server mit den `/api/v1/*`-Endpunkten

## Einrichtung

```bash
cd ios
xcodegen generate
open NimShare.xcodeproj
```

`NimShare.xcodeproj` wird erzeugt und liegt nicht im Git. Nie von Hand bearbeiten: `project.yml` ändern
und nach dem Hinzufügen oder Entfernen von Dateien oder geänderten Einstellungen `xcodegen generate` erneut ausführen.
Das Apple-Team (`KQGPPH4S33`) ist in `project.yml` fest eingetragen; in Xcode ist keine Signatur-Einrichtung nötig.

Build über die Kommandozeile ohne Signatur:

```bash
xcodebuild -project NimShare.xcodeproj -scheme NimShare \
  -destination 'generic/platform=iOS Simulator' build CODE_SIGNING_ALLOWED=NO
```

## Lokaler Server

Store-Builds akzeptieren nur HTTPS-Server. Debug-Builds dürfen zusätzlich `http://localhost` oder
`http://127.0.0.1` verwenden, um gegen einen lokalen Server zu testen (siehe `docs/DEV_SETUP.md`).

## Aufbau

- Reines SwiftUI, keine Fremdbibliotheken.
- `NimShareAPI` — asynchroner URLSession-Client für alle `/api/v1/*`-Endpunkte. Ein 401 auf eine
  angemeldete Anfrage meldet zentral ab (`AuthStore`); große Downloads werden in geschützte
  Temp-Dateien gestreamt (`TmpFile`).
- `AuthStore` — Zustände (booting → needsLogin → signedIn), Token im Schlüsselbund,
  Serveradresse in UserDefaults, Zustand der App-Sperre.
- `TmpFile` — Temp-Dateien mit Dateischutz, beim Start und beim Abmelden aufgeräumt.
- `PrivacyInfo.xcprivacy` — Datenschutz-Manifest; mit den Datenschutzangaben in App Store Connect abgleichen.
