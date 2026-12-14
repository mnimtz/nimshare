import SwiftUI

/// v1.10.82: Meldung-Sheet — App-Store-Blocker Apple 1.2. Jede Ansicht
/// die fremde User-Inhalte zeigt (File-Details, Public Landing, Direct-
/// Share, Contact-Detail, Chat-Message) muss einen „Melden"-Weg haben.
/// Dieser Sheet ist der zentrale Presenter.
struct ReportSheet: View {
    let subjectKind: NimShareAPI.ReportSubjectKind
    let subjectId: UUID
    /// Menschlich lesbarer Anker (Dateiname, Slug, …) für die Admin-Queue.
    let subjectLabel: String?
    /// User dem die Ressource gehört — für Kontext + optionalen Block-Toggle.
    let subjectOwnerUserId: UUID?
    let subjectOwnerName: String?

    /// .NET's Guid.Empty — the backend's "no owner" sentinel value.
    private static let emptyUUID = UUID(uuidString: "00000000-0000-0000-0000-000000000000")!

    @EnvironmentObject var auth: AuthStore
    @Environment(\.dismiss) private var dismiss

    @State private var reason: NimShareAPI.ReportReason = .spam
    @State private var note = ""
    @State private var alsoBlock = false
    @State private var sending = false
    @State private var done = false
    @State private var error: String?
    @State private var blockFailed = false

    var body: some View {
        NavigationStack {
            Form {
                Section("Was ist das Problem?") {
                    Picker("Grund", selection: $reason) {
                        ForEach(NimShareAPI.ReportReason.allCases) { r in
                            Text(r.localizedLabel).tag(r)
                        }
                    }
                    .pickerStyle(.inline)
                    .labelsHidden()
                }
                Section("Details (optional)") {
                    TextField("Weitere Angaben — was ist passiert?", text: $note, axis: .vertical)
                        .lineLimit(3...6)
                }
                // Bug-Fix v1.11.5: `UUID()` erzeugt bei jedem Aufruf eine NEUE
                // zufällige UUID — der Vergleich `ownerId != UUID()` war damit
                // praktisch immer wahr und filterte die vom .NET-Backend als
                // "kein Owner" gesendete Guid.Empty (00000000-...-0000) nie
                // heraus. Fix: gegen die tatsächliche Null-UUID vergleichen.
                if let ownerId = subjectOwnerUserId, ownerId != Self.emptyUUID {
                    Section {
                        Toggle(isOn: $alsoBlock) {
                            VStack(alignment: .leading, spacing: 2) {
                                Text("\(subjectOwnerName ?? "Nutzer") auch blockieren")
                                Text("Du siehst danach keine Direct-Shares oder Kontakte mehr von diesem Nutzer.")
                                    .font(.caption).foregroundStyle(.secondary)
                            }
                        }
                    }
                }
                if let e = error {
                    Section { Text(e).foregroundStyle(Theme.danger2).font(.footnote) }
                }
            }
            .scrollContentBackground(.hidden)
            .background(Theme.bgGradient.ignoresSafeArea())
            .navigationTitle("Melden")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Abbrechen") { dismiss() }
                }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Senden") { Task { await send() } }
                        .disabled(sending)
                }
            }
            .overlay {
                if done {
                    VStack(spacing: 12) {
                        Image(systemName: "checkmark.circle.fill")
                            .font(.system(size: 48)).foregroundStyle(Theme.success2)
                        Text("Meldung ist eingegangen.")
                        Text("Ein Admin sichtet den Report zeitnah.")
                            .font(.caption).foregroundStyle(.secondary)
                        // v1.11.55: "auch blockieren" lief bisher über try? —
                        // schlug es fehl, sah der User trotzdem nur den grünen
                        // Haken und glaubte sich fälschlich geschützt.
                        if blockFailed {
                            Text("Blockieren ist fehlgeschlagen — bitte manuell nachholen.")
                                .font(.caption).foregroundStyle(Theme.danger2)
                        }
                    }
                    .padding(32).background(.thinMaterial, in: RoundedRectangle(cornerRadius: 16))
                }
                if sending { ProgressView() }
            }
        }
    }

    private func send() async {
        guard let api = auth.api else { return }
        sending = true; error = nil; defer { sending = false }
        do {
            try await api.reportContent(kind: subjectKind, subjectId: subjectId,
                reason: reason,
                note: note.isEmpty ? nil : note,
                subjectLabel: subjectLabel,
                subjectOwnerUserId: subjectOwnerUserId)
            if alsoBlock, let ownerId = subjectOwnerUserId {
                do { try await api.blockUser(ownerId, reason: reason.germanLabel) }
                catch { blockFailed = true }
            }
            done = true
            try? await Task.sleep(nanoseconds: 1_500_000_000)
            dismiss()
        } catch let ex {
            error = ex.localizedDescription
        }
    }
}
