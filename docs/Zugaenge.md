# NimShare · Zugänge und Kennungen

Nur Kennungen, **keine Geheimnisse** (Passwörter, Tokens, Schlüssel stehen im Schlüsselbund bzw. in den Azure-App-Settings).

## Apple

| Was | Wert |
|---|---|
| Team-ID | `KQGPPH4S33` (Marcus Nimtz, gleiches Team wie die anderen `email.nimtz.*`-Apps) |
| Bundle-ID | `email.nimtz.nimshare` |
| App-Store-ID | `6793128659` |
| Store-Link | https://apps.apple.com/de/app/nimshare/id6793128659 |
| Signierung | Automatisch; Zertifikat „Apple Distribution: Marcus Nimtz (KQGPPH4S33)“ im Schlüsselbund dieses Macs |
| Mindestversion | iOS 17, iPhone und iPad |

## Server

| Was | Wert |
|---|---|
| Produktion | https://nimshare.com (zeigt die Version aus `VERSION`) |
| Hosting | Azure App Service (Container), Azure Blob Storage, SQLite auf Azure-Files-Mount |
| Container | `ghcr.io/mnimtz/nimshare` (gebaut von `.github/workflows/container.yml` bei Push auf `main` und Tags `v*.*.*`) |
| 1-Klick-Vorlage | `infra/azuredeploy.json` |

## GitHub

| Was | Wert |
|---|---|
| Repo | https://github.com/mnimtz/nimshare (öffentlich, MIT) |
| Standard-Branch | `main` (= Produktion) |
| Lokale `gh`-Anmeldung | Konto `mnimtz` |

## Offen

- Azure-Abo, Ressourcengruppe und App-Service-Name sind hier noch nicht eingetragen (Azure-CLI `az` ist auf diesem Mac nicht installiert).
- App-Store-Connect-API-Schlüssel für automatische Uploads: vorhanden (Team-Schlüssel, ID `55YP9LH5AT`, Datei nur lokal unter `~/.appstoreconnect/private_keys/`, Issuer-ID wie im Pulse-Projekt). Upload: `tools/release/testflight.sh`.
