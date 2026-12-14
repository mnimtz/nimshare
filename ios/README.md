# NimShare iOS

Native SwiftUI app for a self-hosted NimShare server (App Store: bundle `email.nimtz.nimshare`).
iPhone and iPad, iOS/iPadOS 17+. Version and build number live in `project.yml`
(`MARKETING_VERSION`, `CURRENT_PROJECT_VERSION`).

## Features

- **Sign-in** with email + password (JWT in the Keychain), optional TOTP two-factor, password reset.
  Server URL is configurable (default `https://nimshare.com`).
- **Files**: Personal / Public / Group libraries, folder navigation, uploads from the Files app,
  move / copy / rename, multi-select (delete, ZIP download), versions, trash, favorites, AI tags.
- **Preview**: QuickLook for PDFs, images, Office documents, videos.
- **Sharing**: share links (password, expiry, download limit, QR code, email), upload requests,
  direct shares and permissions, link reports.
- **Signatures**: create signature requests, place fields on the PDF, reminders, signed PDF and audit report.
- **Key store**: customers, license pool, documentation links.
- **AI** (needs an AI provider on the server and the user's consent): semantic search, chat with
  citations, greeting with optional coarse-location weather.
- **Admin**: user management and invitations.
- **Face ID / Touch ID app lock** (opt-in), privacy shield in the app switcher.
- **Six languages**: German (source), English, French, Italian, Spanish, Dutch —
  `NimShare/Resources/Localizable.xcstrings` and `InfoPlist.xcstrings`.

## Requirements

- Xcode 27 (Swift 6 language mode), iOS 17+ deployment target
- [XcodeGen](https://github.com/yonaskolb/XcodeGen) — `brew install xcodegen`
- A NimShare server with the `/api/v1/*` endpoints

## Setup

```bash
cd ios
xcodegen generate
open NimShare.xcodeproj
```

`NimShare.xcodeproj` is generated and not checked in — never edit it by hand; change `project.yml`
and run `xcodegen generate` again after adding/removing files or changing settings.
The Apple team (`KQGPPH4S33`) is fixed in `project.yml`, so no signing setup is needed in Xcode.

Command-line build without signing:

```bash
xcodebuild -project NimShare.xcodeproj -scheme NimShare \
  -destination 'generic/platform=iOS Simulator' build CODE_SIGNING_ALLOWED=NO
```

## Local server

Store builds only accept HTTPS servers. Debug builds may also use `http://localhost` or
`http://127.0.0.1` to test against a local server (see `docs/DEV_SETUP.md`).

## Architecture

- Pure SwiftUI, no third-party dependencies.
- `NimShareAPI` — async URLSession client for all `/api/v1/*` endpoints. A 401 on an
  authenticated request signs the user out centrally (`AuthStore`); large downloads are
  streamed to protected temp files (`TmpFile`).
- `AuthStore` — state machine (booting → needsLogin → signedIn), token in the Keychain,
  server URL in UserDefaults, app lock state.
- `TmpFile` — temp files with file protection, cleaned up on launch and sign-out.
- `PrivacyInfo.xcprivacy` — privacy manifest; keep it in sync with App Store Connect privacy answers.
