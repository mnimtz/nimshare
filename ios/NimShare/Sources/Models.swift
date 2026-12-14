import Foundation

// MARK: - Auth
struct LoginResponse: Codable {
    let token: String
    let expiresAt: Date
    let user: UserDto
}

/// Envelope returned by /api/v1/auth/login when the user has 2FA enrolled.
struct TotpChallengeResponse: Codable {
    let requiresTotp: Bool
    let challengeToken: String
}

/// Server login response is *either* the LoginResponse or the challenge.
/// Both cases share a HTTP 200 status; the client discriminates on
/// `requiresTotp`.
enum LoginResult {
    case success(LoginResponse)
    case totpRequired(String)  // challenge token
}

// MARK: - 2FA
struct TotpStatus: Codable {
    let enabled: Bool
    let enrolledAt: Date?
}

struct TotpInitResponse: Codable {
    let secret: String
    let otpAuthUri: String
}

// MARK: - Signatures
struct SignatureRequestDto: Codable, Identifiable, Hashable {
    let id: UUID
    let sourceFileId: UUID
    let sourceFileName: String
    let title: String
    let message: String?
    let status: String
    let deliveryOrder: String
    let createdAt: Date
    let sentAt: Date?
    let completedAt: Date?
    let finalFileId: UUID?
    let participants: [SignatureParticipantDto]
    let fields: [SignatureFieldDto]
}

struct SignatureParticipantDto: Codable, Identifiable, Hashable {
    let id: UUID
    let email: String
    let name: String
    let role: String
    let order: Int
    let status: String
    let viewedAt: Date?
    let signedAt: Date?
}

struct SignatureFieldDto: Codable, Identifiable, Hashable {
    let id: UUID
    let participantId: UUID
    let type: String
    let page: Int
    let anchor: String
    let label: String?
    let value: String?
}

// MARK: - Notifications
struct NotifyDto: Codable, Identifiable, Hashable {
    let id: UUID
    let kind: String
    let title: String
    let body: String?
    let href: String?
    let fileId: UUID?
    let createdAt: Date
    let readAt: Date?

    var isUnread: Bool { readAt == nil }

    var iconName: String {
        switch kind {
        case "DirectShareGranted": return "person.crop.circle.badge.plus"
        case "LinkDownloaded": return "arrow.down.circle.fill"
        case "InviteAccepted": return "checkmark.seal.fill"
        case "QuotaWarning": return "exclamationmark.triangle.fill"
        case "SystemAnnouncement": return "megaphone.fill"
        default: return "bell.fill"
        }
    }
}

struct UserDto: Codable, Identifiable, Equatable {
    let id: UUID
    let email: String
    let displayName: String
    let role: String
    let avatarUrl: String?
    let quotaBytes: Int64
    let preferredCulture: String
}

// MARK: - Browse
struct ScopeTile: Codable, Identifiable, Hashable {
    let scope: String
    let groupId: UUID?
    let name: String

    var id: String {
        scope + (groupId?.uuidString ?? "")
    }
    var systemImage: String {
        switch scope.lowercased() {
        case "personal": return "person.crop.circle.fill"
        case "public": return "globe.europe.africa.fill"
        case "group": return "person.3.fill"
        default: return "folder.fill"
        }
    }
}

struct FolderItem: Codable, Identifiable, Hashable {
    let id: UUID
    let name: String
}

struct FileItem: Codable, Identifiable, Hashable {
    let id: UUID
    let name: String
    let sizeBytes: Int64
    let contentType: String
    let createdAt: Date
    let ownerName: String?
    let aiTags: String?
    let aiRiskFlag: String?

    var tags: [String] {
        guard let t = aiTags, !t.isEmpty else { return [] }
        return t.split(separator: ",").map { $0.trimmingCharacters(in: .whitespaces) }
    }
    var iconName: String {
        let ct = contentType.lowercased()
        if ct.hasPrefix("image/") { return "photo" }
        if ct.hasPrefix("video/") { return "film" }
        if ct.hasPrefix("audio/") { return "waveform" }
        if ct.contains("pdf") { return "doc.richtext" }
        if ct.contains("zip") || ct.contains("compressed") { return "archivebox" }
        if ct.contains("word") || ct.contains("document") { return "doc.text" }
        if ct.contains("sheet") || ct.contains("excel") { return "tablecells" }
        if ct.contains("presentation") || ct.contains("powerpoint") { return "chart.bar.doc.horizontal" }
        if ct.hasPrefix("text/") { return "doc.plaintext" }
        return "doc"
    }
}

struct Breadcrumb: Codable, Hashable {
    let name: String
    let path: String
}

struct BrowseResponse: Codable {
    let subfolders: [FolderItem]
    let files: [FileItem]
    let breadcrumbs: [Breadcrumb]
    let currentFolderId: UUID
    let canWrite: Bool
    let canManage: Bool
}

// MARK: - Links (mirror of server LinkDto)
struct ShareLinkDto: Codable, Identifiable, Hashable {
    let id: UUID
    let slug: String
    let url: String
    let qrCodeUrl: String
    let expiresAt: Date?
    let maxDownloads: Int?
    let downloadCount: Int
    let hitCount: Int
    let hasPassword: Bool
    let isRevoked: Bool
    let createdAt: Date
    // v1.10.66: optional damit alte Server-Versionen ohne dieses Feld
    // weiter dekodieren. LinksView zeigt bei nil alle unter "Meine Links".
    let isPublic: Bool?
    // v1.10.71: "file" | "folder" | nil, + der zugehörige Anzeigename.
    // Damit die Row-UI "📄 Datei: report.pdf" statt "🔗 6rxvbse43e" zeigt.
    let targetKind: String?
    let targetName: String?
    // v1.11.0: Subdomain-Sharing — vollständige URL (https://slug.base.tld)
    // wenn der Link als Subdomain freigegeben wurde. Optional, damit ältere
    // Server ohne dieses Feld weiter dekodieren.
    let subdomainUrl: String?
    // v1.11.18: GET /api/v1/links liefert jetzt dieselbe Menge wie Web
    // (eigene Links + alle Public-Scope-Links anderer Owner + eigene
    // Group-Scope-Links) statt nur OwnerId==me — vorher sah iOS systematisch
    // weniger Links als Web. scope = "private"|"group"|"public".
    let scope: String?
    let isOwnedByMe: Bool?
    let ownerName: String?
    let hasSerialNumber: Bool?
    // v1.11.50: explizites "läuft nie ab". Optional für Rückwärtskompatibilität
    // mit älteren Server-Versionen ohne dieses Feld.
    let isPermanent: Bool?
}

// MARK: - Contacts (v1.10.71 iOS parity — Adressbuch)
struct ContactDto: Codable, Identifiable, Hashable {
    let id: UUID
    let email: String
    let name: String
    let company: String?
    let tags: String?
    let lastUsedAt: Date?
    let useCount: Int
}

/// v1.10.74: NimShare-User als Read-Only-Verzeichnis-Eintrag im Adressbuch.
struct DirectoryUserDto: Codable, Identifiable, Hashable {
    let id: UUID
    let name: String
    let email: String
    let isSelf: Bool
}

// MARK: - Certificates (v1.10.71 iOS parity)
struct CertDto: Codable, Identifiable, Hashable {
    let id: UUID
    let name: String
    let subjectCommonName: String
    let issuer: String
    let notBefore: Date
    let notAfter: Date
    let thumbprint: String
    let isSelfIssued: Bool
    let isDefault: Bool
    let lastUsedAt: Date?
    let useCount: Int
    let createdAt: Date
    let isExpired: Bool
    // v2.0.9 (Server v1.11.80): Admins bekommen ALLE Zertifikate geliefert —
    // isOwn/ownerName steuern Vorauswahl + Beschriftung fremder Einträge.
    // Optional, damit ältere Server-Antworten weiter dekodieren.
    // v2.1.0 (Codecheck): Server liefert `isOwn` (CertificatesController.CertDto),
    // nicht `isMine` — das alte Feld war immer nil, fremde Zertifikate galten
    // als eigene.
    let ownerName: String?
    let isOwn: Bool?
    /// Fehlt das Feld (ältere Server), liefert der Server nur eigene.
    var isMine: Bool { isOwn ?? true }
}

// MARK: - AI Search & Chat (mirror of server SearchHit)
struct SearchHitDto: Codable, Identifiable, Hashable {
    let id: UUID
    let name: String
    let score: Double
    let snippet: String?
    let folderId: UUID?
}

struct ChatResponseDto: Codable {
    let answer: String
    let citations: [SearchHitDto]
}

// MARK: - Preview URL
struct PreviewUrlResponse: Codable {
    let url: String
    let contentType: String?
}

// MARK: - Trash
struct TrashItemDto: Codable, Identifiable, Hashable {
    let id: UUID
    let name: String
    let sizeBytes: Int64
    let contentType: String
    let deletedAt: Date?
    let ownerName: String?
}

// MARK: - Favorites
struct FavoriteDto: Codable, Identifiable, Hashable {
    let id: UUID
    let kind: String     // "file" | "folder"
    let targetId: UUID
    let name: String
    let createdAt: Date
}

struct ToggleFavoriteResponse: Codable {
    let starred: Bool
}

// MARK: - Direct shares (Berechtigungen)
enum DirectSharePermission: String, Codable, CaseIterable, Identifiable {
    case read = "Read"
    case write = "Write"
    var id: String { rawValue }
    var localized: String {
        switch self {
        case .read: return NSLocalizedString("Read", comment: "")
        case .write: return NSLocalizedString("Write", comment: "")
        }
    }
}

struct DirectShareDto: Codable, Identifiable, Hashable {
    let id: UUID
    let fileId: UUID?
    let folderId: UUID?
    let userId: UUID?
    let userDisplayName: String?
    let groupId: UUID?
    let groupName: String?
    let permission: String
    let createdAt: Date

    var permissionEnum: DirectSharePermission { DirectSharePermission(rawValue: permission) ?? .read }
    var displayName: String { userDisplayName ?? groupName ?? "?" }
    var isGroup: Bool { groupId != nil }
}

struct DirectShareUserOption: Codable, Identifiable, Hashable {
    let id: UUID
    let displayName: String
    let email: String
}

struct DirectShareGroupOption: Codable, Identifiable, Hashable {
    let id: UUID
    let name: String
}

// v1.10.104: Folder-Permissions Sheet.
struct FolderPermissionsDto: Codable {
    let folderId: UUID
    let folderName: String
    let scope: String
    let isPrivate: Bool
    let canManage: Bool
    let userGrants: [FolderPermissionUserGrant]
    let groupGrants: [FolderPermissionGroupGrant]
}

struct FolderPermissionUserGrant: Codable, Identifiable, Hashable {
    let id: UUID
    let userId: UUID?
    let displayName: String?
    let email: String?
    let permission: String
    let createdAt: Date

    var label: String { displayName ?? email ?? "?" }
    var permissionEnum: DirectSharePermission { DirectSharePermission(rawValue: permission.capitalized) ?? .read }
}

struct FolderPermissionGroupGrant: Codable, Identifiable, Hashable {
    let id: UUID
    let groupId: UUID?
    let displayName: String?
    let permission: String
    let createdAt: Date

    var label: String { displayName ?? "?" }
    var permissionEnum: DirectSharePermission { DirectSharePermission(rawValue: permission.capitalized) ?? .read }
}

struct SharedWithMeItemDto: Codable, Identifiable, Hashable {
    let kind: String     // "file" | "folder"
    let id: UUID
    let name: String
    let permission: String
    let sharedByName: String
    let sharedAt: Date

    var permissionEnum: DirectSharePermission { DirectSharePermission(rawValue: permission) ?? .read }
}

// MARK: - Activity
struct ActivityDto: Codable, Identifiable, Hashable {
    let kind: String
    let actorName: String
    let summary: String
    let fileId: UUID?
    let folderId: UUID?
    let groupId: UUID?
    let targetUserId: UUID?
    let at: Date

    // Stable per-instance id — the server doesn't emit one for activity, so
    // we synthesise a UUID at decode time. Using timestamp+kind collides on
    // bulk uploads and makes SwiftUI ForEach diffing flicker.
    let localId: UUID = UUID()
    var id: UUID { localId }

    private enum CodingKeys: String, CodingKey {
        case kind, actorName, summary, fileId, folderId, groupId, targetUserId, at
    }

    var iconName: String {
        switch kind {
        case "FileUploaded": return "arrow.up.doc.fill"
        case "FileDeleted": return "trash.fill"
        case "FileRenamed", "FolderRenamed": return "pencil"
        case "FileMoved": return "arrowshape.turn.up.right.fill"
        case "FolderCreated": return "folder.badge.plus"
        case "FolderDeleted": return "folder.badge.minus"
        case "ShareLinkCreated": return "link.badge.plus"
        case "ShareLinkRevoked": return "link.slash"
        case "DirectShareGranted": return "person.crop.circle.badge.plus"
        case "DirectShareRevoked": return "person.crop.circle.badge.xmark"
        case "GroupCreated", "GroupMemberAdded", "GroupMemberRemoved": return "person.3.fill"
        case "UserSignedIn": return "person.crop.circle.fill.badge.checkmark"
        case "UserInvited": return "envelope.badge.fill"
        default: return "clock.fill"
        }
    }
}

// MARK: - API Error
enum ApiError: LocalizedError {
    case notAuthorized
    /// v2.1.0 (Codecheck): 401 auf einem Request OHNE Token (Login, 2FA) —
    /// das ist keine abgelaufene Sitzung, sondern eine falsche Eingabe.
    /// Optional mit Server-Meldung, sonst „E-Mail oder Passwort falsch."
    case invalidCredentials(String?)
    case notFound
    case http(Int, String?)
    case decoding(String)
    case network(String)

    var errorDescription: String? {
        switch self {
        case .notAuthorized: return NSLocalizedString("Not signed in.", comment: "")
        case .invalidCredentials(let msg): return msg ?? String(localized: "E-Mail oder Passwort falsch.")
        case .notFound: return NSLocalizedString("Not found.", comment: "")
        case .http(let code, let body): return Self.humanizeHttp(code: code, body: body)
        case .decoding(let msg): return String(localized: "Antwort des Servers konnte nicht gelesen werden: \(msg)")
        case .network(let msg): return msg
        }
    }

    // v1.10.174: Server-Response-Bodies können bei Azure App Service während
    // eines Container-Restarts riesige HTML-Fehlerseiten sein („Web App -
    // Unavailable" o.ä.). Die dem User als Roh-HTML zu zeigen ist grausam.
    // Wir erkennen HTML-Bodies + Standard-Status-Codes und geben statt dessen
    // freundliche, lokalisierte Kurzmeldungen zurück.
    private static func humanizeHttp(code: Int, body: String?) -> String {
        // v2.0.7 (Audit): der Server rate-limitet inzwischen einzelne Endpoints —
        // 429 bekam bisher den rohen Body ("HTTP 429: {…}") statt einer Meldung.
        if code == 429 {
            return NSLocalizedString("Zu viele Anfragen. Bitte einen Moment warten.",
                                     comment: "shown on HTTP 429 rate limit")
        }
        let raw = (body ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let isHtml = raw.hasPrefix("<!DOCTYPE") || raw.hasPrefix("<html") || raw.contains("<title>")
        // Speziell: Azure/App-Service-„stopped/unavailable"-Seiten haben
        // markante Titel + kommen als 403/503/500 zurück.
        if isHtml && (raw.contains("web app is stopped") || raw.contains("Web App - Unavailable") || raw.contains("Unavailable")) {
            return NSLocalizedString(
                "Server wird gerade aktualisiert. Bitte einen Moment warten und erneut versuchen.",
                comment: "shown when Azure App Service is mid-restart")
        }
        // Andere HTML-Bodies: HTML unterdrücken, generische Status-Meldung.
        if isHtml {
            switch code {
            case 401, 403: return NSLocalizedString("Zugriff verweigert.", comment: "")
            case 404: return NSLocalizedString("Nicht gefunden.", comment: "")
            case 500...599: return String(format: NSLocalizedString("Server-Fehler (%@). Bitte erneut versuchen.", comment: ""), String(code))
            default: return String(format: NSLocalizedString("Server nicht erreichbar (%@).", comment: ""), String(code))
            }
        }
        // JSON/Plaintext-Bodies: Länge begrenzen (kein 5-KB-Trümmerfeld in
        // einem SwiftUI-Text) — die ersten 400 Zeichen reichen.
        let short = raw.count > 400 ? String(raw.prefix(400)) + "…" : raw
        return "HTTP \(code)" + (short.isEmpty ? "" : ": \(short)")
    }
}
