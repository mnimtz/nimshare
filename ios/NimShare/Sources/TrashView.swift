import SwiftUI

struct TrashView: View {
    @EnvironmentObject var auth: AuthStore
    @State private var items: [TrashItemDto] = []
    @State private var loading = true
    @State private var error: String?
    @State private var busy = false
    @State private var pendingPurge: UUID?

    var body: some View {
        Group {
            if loading && items.isEmpty {
                ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity)
            } else if items.isEmpty {
                RSEmptyState(systemImage: "trash", title: "Papierkorb leer",
                             desc: "Gelöschte Dateien landen hier und können wiederhergestellt werden.")
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                List {
                    ForEach(items) { item in
                        HStack(spacing: 12) {
                            FileFormatBadge(name: item.name, size: 34)
                            VStack(alignment: .leading, spacing: 2) {
                                Text(item.name).font(TFont.titleS).foregroundStyle(Theme.textPrimary).lineLimit(2)
                                HStack(spacing: 8) {
                                    if let d = item.deletedAt {
                                        Text(d.formatted(.relative(presentation: .named)))
                                            .font(TFont.caption).foregroundStyle(Theme.textSecondary)
                                    }
                                    Text(ByteCountFormatter.string(fromByteCount: item.sizeBytes, countStyle: .file))
                                        .font(TFont.caption).foregroundStyle(Theme.textSecondary)
                                }
                            }
                        }
                        .padding(.vertical, 4)
                        .listRowBackground(Theme.surface2)
                        .listRowSeparator(.hidden)
                        // Restore is declared first so it sits closest to the
                        // swiped edge — the primary/safer action. Purge stays
                        // behind it and requires a longer swipe.
                        .swipeActions(edge: .trailing, allowsFullSwipe: false) {
                            Button { Task { await restore(item.id) } } label: {
                                Label("Wiederherstellen", systemImage: "arrow.uturn.backward")
                            }
                            .tint(Theme.cyan)
                            Button(role: .destructive) { pendingPurge = item.id } label: {
                                Label("Endgültig", systemImage: "xmark.bin")
                            }
                        }
                    }
                }
                .scrollContentBackground(.hidden)
            }
            if let e = error {
                Text(e).font(.footnote).foregroundStyle(Theme.danger2).padding()
            }
        }
        .background(Theme.bgGradient.ignoresSafeArea())
        // Codecheck 3, N9: endgültiges Löschen nur nach Rückfrage.
        .confirmationDialog("Endgültig löschen?", isPresented: Binding(
            get: { pendingPurge != nil }, set: { if !$0 { pendingPurge = nil } }), titleVisibility: .visible) {
            Button("Endgültig löschen", role: .destructive) {
                if let id = pendingPurge { Task { await purge(id) } }
                pendingPurge = nil
            }
            Button("Abbrechen", role: .cancel) { pendingPurge = nil }
        } message: { Text("Dies kann nicht rückgängig gemacht werden.") }
        .navigationTitle(String(localized: "Papierkorb"))
        .task { await load() }
        .refreshable { await load() }
        .overlay { if busy { ProgressView() } }
    }

    private func load() async {
        guard let api = auth.api else { return }
        loading = true; error = nil
        defer { loading = false }
        do { items = try await api.listTrash() }
        catch is CancellationError { /* Pull-Refresh/Task-Cancel — kein Fehler */ }
        catch let ex { error = ex.localizedDescription }
    }

    private func restore(_ id: UUID) async {
        guard let api = auth.api else { return }
        busy = true; defer { busy = false }
        do { try await api.restoreFromTrash(id); await load() }
        catch is CancellationError { /* Pull-Refresh/Task-Cancel — kein Fehler */ }
        catch let ex { error = ex.localizedDescription }
    }

    private func purge(_ id: UUID) async {
        guard let api = auth.api else { return }
        busy = true; defer { busy = false }
        do { try await api.purgeFromTrash(id); await load() }
        catch is CancellationError { /* Pull-Refresh/Task-Cancel — kein Fehler */ }
        catch let ex { error = ex.localizedDescription }
    }
}
