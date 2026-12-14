import SwiftUI

struct MainTabView: View {
    var body: some View {
        TabView {
            NavigationStack { BrowseRootView() }
                .tabItem { Label("Dateien", systemImage: "folder.fill") }
            NavigationStack { KIView() }
                .tabItem { Label("KI", systemImage: "sparkles") }
            NavigationStack { NotificationsView() }
                .tabItem { Label("Meldungen", systemImage: "bell.fill") }
            NavigationStack { ProfileView() }
                // v1.11.63: "Profil" umbenannt — die Seite enthält längst mehr
                // als Profil-Infos (Sicherheit, Server, Rechtliches, jetzt auch
                // Aktivität), Marcus's Feedback: der Name ist missverständlich.
                .tabItem { Label("Einstellungen", systemImage: "gearshape.fill") }
        }
        .modifier(SidebarAdaptableTabs())
    }
}

/// Richtung B (14.12.2026): Auf dem iPad (und auf dem Mac als iPad-App) werden
/// die Tabs ab iOS 18 zur Seitenleiste; auf dem iPhone bleibt die Tab-Leiste.
private struct SidebarAdaptableTabs: ViewModifier {
    func body(content: Content) -> some View {
        if #available(iOS 18.0, *) {
            content.tabViewStyle(.sidebarAdaptable)
        } else {
            content
        }
    }
}
