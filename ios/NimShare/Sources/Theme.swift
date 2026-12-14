import SwiftUI

enum Theme {
    /// Richtung B: Akzent #1f5fd6 (Name bleibt aus Kompatibilität) — wie die Website.
    static let tungstenBlue = Color(red: 0.122, green: 0.373, blue: 0.839)
    /// Richtung B: Nacht #0b2552.
    static let tungstenDark = Color(red: 0.043, green: 0.145, blue: 0.322)
    static let softBackground = Color(.systemGroupedBackground)
    static let cardBackground = Color(.secondarySystemGroupedBackground)
    static let warnRed = Color(red: 0.78, green: 0.20, blue: 0.20)
    static let aiBlueTintBg = Color(red: 0.890, green: 0.929, blue: 1.0) // Eis hell #e3edff
}

extension Color {
    /// Deterministic tint per string (used for group / avatar badges).
    static func hashTint(_ s: String) -> Color {
        var h: UInt64 = 5381
        for b in s.utf8 { h = ((h << 5) &+ h) &+ UInt64(b) }
        let hue = Double(h % 360) / 360.0
        return Color(hue: hue, saturation: 0.45, brightness: 0.82)
    }
}
