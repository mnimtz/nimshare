import SwiftUI
import UniformTypeIdentifiers

struct FolderBrowserView: View {
    @EnvironmentObject var auth: AuthStore
    let scope: String
    let groupId: UUID?
    let path: String
    let title: String

    @State private var data: BrowseResponse?
    @State private var loading = true
    @State private var error: String?
    @State private var previewFile: FileItem?
    @State private var directShareTarget: DirectShareSheet.Target?
    @State private var directShareName: String = ""
    // v1.10.71: statt Quick-Sheet mit URL — vollwertige Create-Sheets
    // mit Slug/Passwort/Ablauf/etc. Web-Parity.
    @State private var shareTarget: ShareLinkCreateSheet.Target?
    @State private var shareItemName: String = ""
    @State private var showUploadRequest = false
    // v1.10.72: Multi-Selektion + Bulk-Actions (Web-Parity).
    @State private var editMode: EditMode = .inactive
    @State private var selection = Set<UUID>()
    @State private var bulkPickerOp: BulkOp?
    enum BulkOp: Identifiable {
        case move, copy
        var id: String { self == .move ? "m" : "c" }
    }
    // v1.10.66: Ergebnis eines schnellen Share-Link/Upload-Request Create
    // — wird als Bottom-Sheet mit URL + Copy/Teilen gezeigt.
    @State private var linkResult: LinkResult?
    @State private var busy = false
    // v1.10.70: Rename + Folder-Picker States. Alert für Rename (kurzer
    // Text-Input reicht), Sheet für Move/Copy-Target-Auswahl.
    @State private var renaming: (kind: String, id: UUID, current: String)?
    @State private var renameText: String = ""
    @State private var newFolderParent: UUID?
    @State private var newFolderName: String = ""
    // v1.11.42 — Marcus: "wie lade ich etwas in einen Ordner hoch aus der
    // app? nirgends find ich dazu was." — es gab tatsächlich KEINEN
    // direkten Datei-Upload aus dem Browser (nur "Upload anfordern" =
    // Upload-Request-LINK für andere, kein Upload durch einen selbst).
    @State private var showFileUpload = false
    @State private var uploadBusy = false
    @State private var pickerOp: FolderPickerOp?

    enum FolderPickerOp: Identifiable {
        case move(fileId: UUID, name: String)
        case copy(fileId: UUID, name: String)
        // v1.10.113: Ordner verschieben/kopieren (Web-Parität).
        case moveFolder(folderId: UUID, name: String)
        case copyFolder(folderId: UUID, name: String)
        var id: String {
            switch self {
            case .move(let f, _): return "m-\(f)"
            case .copy(let f, _): return "c-\(f)"
            case .moveFolder(let f, _): return "mf-\(f)"
            case .copyFolder(let f, _): return "cf-\(f)"
            }
        }
    }
    // v1.10.79: Delete-Confirmation. Kein One-Tap-Datenverlust mehr.
    @State private var pendingDelete: (id: UUID, name: String)?
    // v1.10.113: separate Ordner-Löschbestätigung (rekursiv).
    @State private var pendingFolderDelete: (id: UUID, name: String)?
    // v1.10.113: Upload-Anfrage für einen bestimmten Ordner.
    @State private var uploadReqFolderName: String?
    @State private var uploadReqFolderId: UUID?
    // v1.10.104: Berechtigungen-Sheet (Public „Windows-ACL"). Nur für
    // Public-Scope-Ordner sinnvoll — Long-Press blendet den Eintrag
    // in Personal/Group aus.
    struct PermissionsTargetRef: Identifiable {
        let id: UUID
        let name: String
    }
    @State private var permissionsTarget: PermissionsTargetRef?

    // v1.10.195: Ansichtsmodus (Liste/Kacheln/Vorschau), app-weit persistiert.
    @AppStorage("browser.viewMode") private var viewModeRaw: String = BrowserViewMode.list.rawValue
    private var viewMode: BrowserViewMode { BrowserViewMode(rawValue: viewModeRaw) ?? .list }

    // v1.10.151: Track laufender Download-/Zip-Tasks, damit sie beim Verlassen
    // der View abgebrochen werden. Vorher liefen 500-MB-Bulk-Zips im Hintergrund
    // weiter und die Completion feuerte in einen nicht mehr sichtbaren View.
    @State private var activeTransfers: [Task<Void, Never>] = []
    private func track(_ t: Task<Void, Never>) {
        activeTransfers.removeAll { $0.isCancelled }
        activeTransfers.append(t)
    }

    struct LinkResult: Identifiable {
        let id = UUID()
        let title: String
        let url: String
    }

    var body: some View {
        Group {
            if loading && data == nil {
                ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity)
            } else if let e = error, data == nil {
                errorView(e)
            } else if let d = data {
                // v1.10.195: Liste vs. Kachel-Raster je nach Ansichtsmodus.
                if viewMode == .list {
                    list(d)
                } else {
                    gridView(d)
                }
            }
        }
        .navigationTitle(title)
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            // v1.10.195: Ansichts-Umschalter Liste/Kacheln/Vorschau.
            ToolbarItem(placement: .topBarTrailing) {
                BrowserViewModeMenu(rawMode: $viewModeRaw)
                    .disabled(editMode == .active)
            }
            // v1.10.72: Auswahl-Modus (Bulk-Selection wie im Web).
            ToolbarItem(placement: .topBarTrailing) {
                if editMode == .active {
                    Button("Fertig") {
                        editMode = .inactive
                        selection.removeAll()
                    }
                } else {
                    Menu {
                        // v1.10.195: Multi-Select hängt an der List-Selection
                        // — im Kachel-Modus daher ausgeblendet.
                        if viewMode == .list {
                            Button {
                                editMode = .active
                            } label: {
                                Label("Auswahl", systemImage: "checkmark.circle")
                            }
                            Divider()
                        }
                        // v1.11.42: Datei-Upload aus der App heraus — fehlte
                        // komplett (nur "Upload anfordern" = Link für andere).
                        Button {
                            showFileUpload = true
                        } label: {
                            Label("Datei hochladen", systemImage: "square.and.arrow.up")
                        }
                        // v2.1.0 (Codecheck): kein zweiter, paralleler Import.
                        .disabled(uploadBusy || busy)
                        if let cur = data?.currentFolderId {
                            Button {
                                // v1.11.42: SwiftUI schluckt gelegentlich einen
                                // Alert, dessen isPresented-State im selben
                                // Transaction-Tick wie das Schließen eines
                                // Menüs auf true springt (bekannter Menu+Alert-
                                // Timing-Bug) — Marcus's Report "Neuer Ordner
                                // tut nichts". Ein Tick versetzt umgeht das.
                                DispatchQueue.main.async {
                                    newFolderParent = cur
                                    newFolderName = ""
                                }
                            } label: {
                                Label("Neuer Unterordner", systemImage: "folder.badge.plus")
                            }
                        }
                        Button {
                            showUploadRequest = true
                        } label: {
                            Label("Upload anfordern", systemImage: "square.and.arrow.down")
                        }
                    } label: {
                        Image(systemName: "plus.circle")
                    }
                    .disabled(busy)
                }
            }
        }
        .environment(\.editMode, $editMode)
        .safeAreaInset(edge: .bottom) {
            if editMode == .active && !selection.isEmpty {
                bulkBar
            }
        }
        .task(id: path) { await load() }
        .refreshable { await load() }
        .onDisappear {
            // v1.10.151: laufende Downloads/Zips beim Verlassen abbrechen.
            activeTransfers.forEach { $0.cancel() }
            activeTransfers.removeAll()
        }
        .sheet(item: $previewFile) { file in
            FileDetailView(file: file)
        }
        .sheet(item: $directShareTarget) { target in
            DirectShareSheet(target: target, itemName: directShareName)
        }
        // v1.10.104: PermissionsSheet für Public-Ordner (Privacy-Toggle + ACL)
        .sheet(item: $permissionsTarget) { ref in
            PermissionsSheet(folderId: ref.id, folderName: ref.name)
        }
        .sheet(item: $linkResult) { r in
            NavigationStack {
                LinkResultSheet(title: r.title, url: r.url)
            }.presentationDetents([.medium])
        }
        // v1.10.71: vollwertige Freigabelink-Create-Sheet
        .sheet(item: $shareTarget) { t in
            ShareLinkCreateSheet(target: t, itemName: shareItemName)
        }
        .sheet(isPresented: $showUploadRequest, onDismiss: { uploadReqFolderName = nil; uploadReqFolderId = nil }) {
            UploadRequestCreateSheet(targetFolderName: uploadReqFolderName, targetFolderId: uploadReqFolderId)
        }
        // v1.11.42: direkter Datei-Upload aus dem Browser in den aktuell
        // geöffneten Ordner — beliebiger Dateityp, mehrere auf einmal.
        .fileImporter(isPresented: $showFileUpload, allowedContentTypes: [.item], allowsMultipleSelection: true) { result in
            Task { await handleFileUpload(result) }
        }
        // v1.10.72: Bulk-Move/Copy — dasselbe FolderPickerSheet wie
        // Single-Item, aber loopt über die Selection.
        .sheet(item: $bulkPickerOp) { op in
            // v2.1.0 (Codecheck): String(localized:) — als Interpolation in einem
            // String blieben diese Titel immer Deutsch.
            FolderPickerSheet(title: op == .move ? String(localized: "\(selection.count) verschieben nach")
                                                 : String(localized: "\(selection.count) kopieren nach"),
                               crossScope: op == .copy, currentScope: scope, currentGroupId: groupId) { targetId, _ in
                Task { await bulkMoveOrCopy(op, targetId: targetId) }
            }
        }
        // v1.10.70: Move/Copy → Folder-Picker-Sheet öffnen
        .sheet(item: $pickerOp) { op in
            switch op {
            case .move(let fid, let name):
                FolderPickerSheet(title: String(localized: "\"\(name)\" verschieben nach"),
                                   crossScope: false, currentScope: scope, currentGroupId: groupId) { targetId, targetPath in
                    Task { await performMove(fileId: fid, targetId: targetId, targetPath: targetPath) }
                }
            case .copy(let fid, let name):
                FolderPickerSheet(title: String(localized: "\"\(name)\" kopieren nach"),
                                   crossScope: true, currentScope: scope, currentGroupId: groupId) { targetId, targetPath in
                    Task { await performCopy(fileId: fid, targetId: targetId, targetPath: targetPath) }
                }
            case .moveFolder(let fid, let name):
                FolderPickerSheet(title: String(localized: "\"\(name)\" verschieben nach"),
                                   crossScope: false, currentScope: scope, currentGroupId: groupId, excludeFolderId: fid) { targetId, targetPath in
                    Task { await performMoveFolder(folderId: fid, targetId: targetId, targetPath: targetPath) }
                }
            case .copyFolder(let fid, let name):
                FolderPickerSheet(title: String(localized: "\"\(name)\" kopieren nach"),
                                   crossScope: true, currentScope: scope, currentGroupId: groupId, excludeFolderId: fid) { targetId, targetPath in
                    Task { await performCopyFolder(folderId: fid, targetId: targetId, targetPath: targetPath) }
                }
            }
        }
        // v1.10.113: Ordner-Löschbestätigung (rekursiv → Papierkorb).
        .alert("Ordner löschen?", isPresented: Binding(
            get: { pendingFolderDelete != nil },
            set: { if !$0 { pendingFolderDelete = nil } }
        )) {
            Button("Abbrechen", role: .cancel) { pendingFolderDelete = nil }
            Button("In Papierkorb", role: .destructive) {
                if let d = pendingFolderDelete { Task { await deleteFolder(d.id) } }
                pendingFolderDelete = nil
            }
        } message: {
            Text(#"„\#(pendingFolderDelete?.name ?? "")" wird mit seinem gesamten Inhalt in den Papierkorb verschoben."#)
        }
        // v1.10.70: Rename-Alert (Datei ODER Ordner)
        .alert("Umbenennen", isPresented: Binding(
            get: { renaming != nil },
            set: { if !$0 { renaming = nil } }
        )) {
            TextField("Name", text: $renameText)
            Button("Abbrechen", role: .cancel) { renaming = nil }
            // v1.11.55: gleicher Race wie beim "Anlegen"-Button (v1.11.47) —
            // der Tap löst gleichzeitig den Button-Callback UND SwiftUI's
            // Alert-Dismiss aus (setzt renaming via isPresented-Binding auf
            // nil). Werte HIER synchron einfangen statt erst im Task zu lesen.
            Button("OK") {
                let target = renaming
                let newName = renameText
                Task { await performRename(target: target, newName: newName) }
            }
        } message: {
            Text(renaming.map { String(localized: "Neuer Name für \"\($0.current)\"") } ?? "")
        }
        // v1.10.70: Neuer-Unterordner-Alert
        .alert("Neuer Ordner", isPresented: Binding(
            get: { newFolderParent != nil },
            set: { if !$0 { newFolderParent = nil } }
        )) {
            TextField("Ordnername", text: $newFolderName)
            Button("Abbrechen", role: .cancel) { newFolderParent = nil }
            // v1.11.47 FIX: Marcus's Report "Test-Ordner erscheint niemals,
            // kein Fehler" — der Tap auf "Anlegen" löst GLEICHZEITIG den
            // Button-Callback UND SwiftUI's automatisches Alert-Dismiss aus
            // (das newFolderParent via der isPresented-Binding auf nil
            // setzt). Der Task{}-Block las newFolderParent bisher erst beim
            // tatsächlichen Start — je nach Scheduling-Reihenfolge konnte
            // das schon nil sein, der guard in performCreateFolder() gab
            // dann still auf (kein Ordner, kein Fehler). Fix: Werte HIER,
            // synchron im Tap-Callback, in lokale Konstanten einfangen,
            // bevor irgendein Dismiss-Timing sie zurücksetzen kann.
            Button("Anlegen") {
                let parent = newFolderParent
                let name = newFolderName
                Task { await performCreateFolder(parent: parent, name: name) }
            }
        } message: {
            Text("Name für den neuen Unterordner")
        }
        .overlay { if busy { ProgressView().padding(24).background(.thinMaterial, in: RoundedRectangle(cornerRadius: 12)) } }
        // v1.10.79: Delete-Confirmation für Datei-Löschen. Kein One-Tap-
        // Datenverlust mehr aus Kontext-Menü oder Swipe.
        .confirmationDialog(
            pendingDelete.map { String(localized: "\"\($0.name)\" in Papierkorb?") } ?? "",
            isPresented: Binding(get: { pendingDelete != nil }, set: { if !$0 { pendingDelete = nil } }),
            titleVisibility: .visible
        ) {
            if let d = pendingDelete {
                Button("Löschen", role: .destructive) {
                    let id = d.id; pendingDelete = nil
                    Task { await deleteFile(id) }
                }
                Button("Abbrechen", role: .cancel) { pendingDelete = nil }
            }
        } message: {
            Text("Die Datei landet im Papierkorb und kann von dort wiederhergestellt werden.")
        }
        // v1.10.79: Aktion-Fehler-Alert. Vorher wurden Fehler aus Move/Copy/
        // Rename/Delete nur in `error` geschrieben, aber nur im initial-
        // Load-State (`data == nil`) angezeigt. Nach erfolgreichem Load
        // waren alle Folgefehler unsichtbar — User dachte alles OK, obwohl
        // z.B. „5 OK, 3 fehlgeschlagen" nirgendwo auftauchte.
        .alert("Fehler", isPresented: Binding(
            get: { error != nil && data != nil },
            set: { if !$0 { error = nil } }
        )) {
            Button("OK", role: .cancel) { error = nil }
        } message: {
            Text(error ?? "")
        }
    }

    private func list(_ d: BrowseResponse) -> some View {
        // v1.10.72: List mit selection-Set → Multi-Select im EditMode.
        // Nur Files sind selektierbar (Folders navigierbar; bulk-ops
        // operieren nur auf Files — analog Web).
        // v1.11.70 (redesign-Pilot): nur die Präsentation angepasst — Karten-
        // Optik statt Standard-List-Insets, `⋯`-Menü pro Zeile (dasselbe
        // fileMenu/folderMenu wie vorher per Kontextmenü), Format-Badge
        // statt SF-Symbol-Ordner-Icon. Auswahl/Bulk/Swipe-Logik unverändert.
        List(selection: $selection) {
            if !d.subfolders.isEmpty {
                Section {
                    ForEach(d.subfolders) { f in
                        NavigationLink {
                            FolderBrowserView(
                                scope: scope, groupId: groupId,
                                path: joinPath(path, f.name),
                                title: f.name
                            )
                        } label: {
                            folderRow(f)
                        }
                        .contextMenu { folderMenu(f) }
                        .listRowBackground(Theme.surface2)
                        .listRowSeparator(.hidden)
                        // v1.11.5: Ohne dies wird die Row im EditMode (Auswahl-Modus)
                        // von List(selection:) als selektierbar behandelt — der
                        // NavigationLink navigiert dann NICHT mehr, sondern der Tap
                        // fügt die Folder-ID stattdessen ins File-only selection-Set
                        // ein. Bulk-Ops (Delete/Zip/Move/Copy) erwarten aber nur
                        // File-IDs und würden mit einer Folder-ID fehlschlagen.
                        .selectionDisabled()
                    }
                } header: { RSSectionHeader(title: "Ordner") }
            }
            if !d.files.isEmpty {
                Section {
                    ForEach(d.files) { f in
                        Group {
                            if editMode == .active {
                                // Im Auswahl-Modus: Row selbst als
                                // selection-Target — Tap toggelt Checkmark.
                                FileRowView(file: f, onMenu: { fileMenu(f) })
                            } else {
                                Button { previewFile = f } label: {
                                    FileRowView(file: f, onMenu: { fileMenu(f) })
                                }
                                .buttonStyle(.plain)
                            }
                        }
                        .contextMenu { fileMenu(f) }
                        .listRowBackground(Theme.surface2)
                        .listRowSeparator(.hidden)
                        .swipeActions(edge: .trailing, allowsFullSwipe: false) {
                            Button(role: .destructive) { pendingDelete = (f.id, f.name) } label: {
                                Label("Löschen", systemImage: "trash")
                            }
                            Button { Task { await toggleFav(fileId: f.id) } } label: {
                                Label("Fav", systemImage: "star")
                            }.tint(Theme.yellow)
                            Button {
                                shareItemName = f.name
                                shareTarget = .file(f.id)
                            } label: {
                                Label("Teilen", systemImage: "link.badge.plus")
                            }.tint(Theme.cyan)
                        }
                    }
                } header: { RSSectionHeader(title: "Dateien") }
            }
            if d.subfolders.isEmpty && d.files.isEmpty {
                RSEmptyState(systemImage: "tray", title: "Leer", desc: "Dieser Ordner ist leer.")
                    .listRowBackground(Color.clear)
                    .listRowSeparator(.hidden)
            }
        }
        .scrollContentBackground(.hidden)
        .background(Theme.bgGradient.ignoresSafeArea())
    }

    /// v1.11.70: Ordner-Zeile im Karten-Stil, ersetzt das schlichte
    /// SF-Symbol+Text-HStack — matched die Optik der neuen FileRowView.
    private func folderRow(_ f: FolderItem) -> some View {
        HStack(spacing: 12) {
            Image(systemName: "folder.fill")
                .font(.system(size: 18, weight: .semibold))
                .foregroundStyle(Theme.navyFg)
                .frame(width: 36, height: 36)
                .background(RoundedRectangle(cornerRadius: 10).fill(Theme.navy.opacity(0.12)))
            Text(f.name)
                .font(TFont.titleS)
                .foregroundStyle(Theme.textPrimary)
            Spacer()
        }
        .padding(.vertical, 4)
    }

    // MARK: - Kontextmenüs (v1.10.195: extrahiert, damit Liste UND
    // Kachel-Modi exakt dieselben Menüs zeigen)

    // v1.10.105: EIN Berechtigungen-Eintrag pro Scope statt zwei.
    // Konsolidiert:
    //   • Public → PermissionsSheet (Grants + Privacy-Toggle) — heißt
    //     weiterhin „Berechtigungen…"
    //   • Personal/Group → DirectShareSheet (nur Grants) — v1.10.195
    //     umbenannt in „Für Benutzer freigeben…" (Marcus fand den
    //     Direct-Share unter „Berechtigungen…" nicht)
    @ViewBuilder
    private func folderMenu(_ f: FolderItem) -> some View {
        Button {
            shareItemName = f.name
            shareTarget = .folder(f.id)
        } label: { Label("Freigabelink erstellen", systemImage: "link.badge.plus") }
        if scope.lowercased() == "public" {
            Button {
                permissionsTarget = PermissionsTargetRef(id: f.id, name: f.name)
            } label: { Label("Berechtigungen…", systemImage: "lock.shield") }
        } else {
            Button {
                directShareName = f.name
                directShareTarget = .folder(f.id)
            } label: { Label("Für Benutzer freigeben…", systemImage: "person.badge.plus") }
        }
        // v1.10.113: Upload anfordern für DIESEN Ordner (Web-Parität).
        Button {
            uploadReqFolderName = f.name
            uploadReqFolderId = f.id
            showUploadRequest = true
        } label: { Label("Upload anfordern", systemImage: "tray.and.arrow.down") }
        Button {
            // v1.11.42: siehe Kommentar bei der Toolbar-Variante — Menu+Alert
            // Timing-Fix.
            DispatchQueue.main.async {
                newFolderParent = f.id
                newFolderName = ""
            }
        } label: { Label("Neuer Unterordner", systemImage: "folder.badge.plus") }
        Button {
            renaming = ("folder", f.id, f.name)
            renameText = f.name
        } label: { Label("Umbenennen", systemImage: "pencil") }
        // v1.10.113: Ordner verschieben/kopieren (Backend v1.10.110).
        Button {
            pickerOp = .moveFolder(folderId: f.id, name: f.name)
        } label: { Label("Verschieben nach…", systemImage: "folder") }
        Button {
            pickerOp = .copyFolder(folderId: f.id, name: f.name)
        } label: { Label("Kopieren nach…", systemImage: "doc.on.doc") }
        Button { Task { await toggleFav(folderId: f.id) } } label: {
            Label("Favorit", systemImage: "star")
        }
        Button(role: .destructive) { pendingFolderDelete = (f.id, f.name) } label: {
            Label("In Papierkorb", systemImage: "trash")
        }
    }

    @ViewBuilder
    private func fileMenu(_ f: FileItem) -> some View {
        Button { previewFile = f } label: { Label("Vorschau", systemImage: "eye") }
        Button {
            track(Task { await downloadFile(f) })
        } label: { Label("Herunterladen", systemImage: "arrow.down.circle") }
        Button {
            shareItemName = f.name
            shareTarget = .file(f.id)
        } label: { Label("Freigabelink erstellen", systemImage: "link.badge.plus") }
        // v1.10.195: hieß „Berechtigungen…" — Direct-Share war so nicht
        // auffindbar.
        Button {
            directShareName = f.name
            directShareTarget = .file(f.id)
        } label: { Label("Für Benutzer freigeben…", systemImage: "person.badge.plus") }
        Button {
            pickerOp = .move(fileId: f.id, name: f.name)
        } label: { Label("Verschieben nach…", systemImage: "folder") }
        Button {
            pickerOp = .copy(fileId: f.id, name: f.name)
        } label: { Label("Kopieren nach…", systemImage: "doc.on.doc") }
        Button {
            renaming = ("file", f.id, f.name)
            renameText = f.name
        } label: { Label("Umbenennen", systemImage: "pencil") }
        Button { Task { await toggleFav(fileId: f.id) } } label: {
            Label("Favorit", systemImage: "star")
        }
        Button(role: .destructive) { pendingDelete = (f.id, f.name) } label: {
            Label("In Papierkorb", systemImage: "trash")
        }
    }

    // MARK: - Kachel-Ansichten (v1.10.195)

    private func gridView(_ d: BrowseResponse) -> some View {
        let columns = Array(repeating: GridItem(.flexible(), spacing: 12),
                            count: viewMode == .grid ? 3 : 2)
        return ScrollView {
            if d.subfolders.isEmpty && d.files.isEmpty {
                RSEmptyState(systemImage: "tray", title: "Leer",
                             desc: "Dieser Ordner ist leer.")
                    .padding(.top, 60)
            } else {
                LazyVGrid(columns: columns, spacing: 16) {
                    ForEach(d.subfolders) { f in
                        NavigationLink {
                            FolderBrowserView(
                                scope: scope, groupId: groupId,
                                path: joinPath(path, f.name),
                                title: f.name
                            )
                        } label: {
                            FolderTileView(name: f.name, mode: viewMode)
                        }
                        .buttonStyle(.plain)
                        .contextMenu { folderMenu(f) }
                    }
                    ForEach(d.files) { f in
                        Button { previewFile = f } label: {
                            FileTileView(file: f, mode: viewMode)
                        }
                        .buttonStyle(.plain)
                        .contextMenu { fileMenu(f) }
                    }
                }
                .padding(Theme.Space.md)
            }
        }
        .background(Theme.bgGradient.ignoresSafeArea())
    }

    private func joinPath(_ base: String, _ segment: String) -> String {
        var allowed = CharacterSet.urlPathAllowed
        allowed.remove(charactersIn: "/")
        let escaped = segment.addingPercentEncoding(withAllowedCharacters: allowed) ?? segment
        return base.isEmpty ? escaped : base + "/" + escaped
    }

    private func errorView(_ e: String) -> some View {
        VStack(spacing: 12) {
            Image(systemName: "exclamationmark.triangle").font(.largeTitle).foregroundStyle(Theme.danger2)
            Text(e).multilineTextAlignment(.center).padding(.horizontal)
            Button("Erneut versuchen") { Task { await load() } }
        }.frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    private func load() async {
        guard let api = auth.api else { return }
        loading = true; error = nil
        defer { loading = false }
        do {
            data = try await api.browse(scope: scope, groupId: groupId, path: path.isEmpty ? nil : path)
        } catch let e as ApiError {
            // v2.1.0 (Codecheck): 401 meldet AuthStore zentral ab (nur für das
            // aktuelle Token) — kein eigenes signOut() mehr.
            error = e.localizedDescription
        } catch is CancellationError { /* Pull-Refresh/Task-Cancel — kein Fehler */ } catch let ex { error = ex.localizedDescription }
    }

    private func toggleFav(fileId: UUID? = nil, folderId: UUID? = nil) async {
        guard let api = auth.api else { return }
        do { _ = try await api.toggleFavorite(fileId: fileId, folderId: folderId) }
        catch is CancellationError { /* Pull-Refresh/Task-Cancel — kein Fehler */ }
        catch let ex { error = ex.localizedDescription }
    }

    private func deleteFile(_ id: UUID) async {
        guard let api = auth.api else { return }
        do {
            try await api.deleteFile(id)
            await load()
        } catch is CancellationError { /* Pull-Refresh/Task-Cancel — kein Fehler */ } catch let ex { error = ex.localizedDescription }
    }

    // v1.10.113: Ordner-Operationen (Web-Parität).
    private func deleteFolder(_ id: UUID) async {
        guard let api = auth.api else { return }
        do { try await api.deleteFolder(id: id, force: true); await load() }
        catch is CancellationError { /* Pull-Refresh/Task-Cancel — kein Fehler */ }
        catch let ex { error = ex.localizedDescription }
    }
    private func performMoveFolder(folderId: UUID, targetId: UUID, targetPath: String) async {
        guard let api = auth.api else { return }
        do { try await api.moveFolder(id: folderId, targetFolderId: targetId); await load() }
        catch is CancellationError { /* Pull-Refresh/Task-Cancel — kein Fehler */ }
        catch let ex { error = ex.localizedDescription }
    }
    private func performCopyFolder(folderId: UUID, targetId: UUID, targetPath: String) async {
        guard let api = auth.api else { return }
        do { try await api.copyFolder(id: folderId, targetFolderId: targetId); await load() }
        catch is CancellationError { /* Pull-Refresh/Task-Cancel — kein Fehler */ }
        catch let ex { error = ex.localizedDescription }
    }

    // v1.10.66: Share-Link mit Default-Optionen erstellen. Der User sieht
    // sofort die URL im Bottom-Sheet und kann kopieren/teilen.
    private func createShareLink(fileId: UUID? = nil, folderId: UUID? = nil, name: String) async {
        guard let api = auth.api else { return }
        busy = true; defer { busy = false }
        do {
            let link = try await api.createShareLink(fileId: fileId, folderId: folderId)
            linkResult = LinkResult(title: String(localized: "Freigabelink: \(name)"), url: link.url)
        } catch is CancellationError { /* Pull-Refresh/Task-Cancel — kein Fehler */ } catch let ex { error = ex.localizedDescription }
    }

    private func createUploadRequest() async {
        guard let api = auth.api else { return }
        busy = true; defer { busy = false }
        do {
            let r = try await api.createUploadRequest(message: nil)
            linkResult = LinkResult(title: String(localized: "Upload-Anforderung"), url: r.url)
        } catch is CancellationError { /* Pull-Refresh/Task-Cancel — kein Fehler */ } catch let ex { error = ex.localizedDescription }
    }

    /// v1.10.72: Fixierte Bottom-Bar mit Bulk-Actions — sichtbar wenn
    /// Auswahl-Modus aktiv UND mind. eine Datei markiert ist.
    private var bulkBar: some View {
        HStack(spacing: 16) {
            Text("\(selection.count) markiert").font(.footnote).foregroundStyle(.secondary)
            Spacer()
            Button {
                bulkPickerOp = .move
            } label: { Image(systemName: "folder") }
                .disabled(busy)
            Button {
                bulkPickerOp = .copy
            } label: { Image(systemName: "doc.on.doc") }
                .disabled(busy)
            Button {
                track(Task { await bulkDownloadZip() })
            } label: { Image(systemName: "arrow.down.circle") }
                .disabled(busy)
            Button(role: .destructive) {
                Task { await bulkDelete() }
            } label: { Image(systemName: "trash") }
                .disabled(busy)
        }
        .padding(.horizontal, 16).padding(.vertical, 10)
        .background(.thinMaterial)
    }

    private func bulkDelete() async {
        guard let api = auth.api else { return }
        busy = true; defer { busy = false }
        do {
            try await api.bulkDeleteFiles(Array(selection))
            selection.removeAll()
            editMode = .inactive
            await load()
        } catch is CancellationError { /* Pull-Refresh/Task-Cancel — kein Fehler */ } catch let ex { error = ex.localizedDescription }
    }

    private func bulkDownloadZip() async {
        guard let api = auth.api else { return }
        busy = true; defer { busy = false }
        do {
            // v2.1.0 (Codecheck A7): ZIP kommt bereits als geschützte TmpFile-
            // Datei (gestreamt, nicht mehr komplett im RAM).
            let dest = try await api.bulkZipFiles(Array(selection))
            selection.removeAll()
            editMode = .inactive
            await MainActor.run { TmpFile.presentShareSheet(for: [dest]) }
        } catch is CancellationError { /* Pull-Refresh/Task-Cancel — kein Fehler */ } catch let ex { error = ex.localizedDescription }
    }

    private func bulkMoveOrCopy(_ op: BulkOp, targetId: UUID) async {
        guard let api = auth.api else { return }
        busy = true; defer { busy = false }
        var ok = 0, fail = 0
        for id in selection {
            do {
                switch op {
                case .move: try await api.moveFile(id: id, targetFolderId: targetId); ok += 1
                case .copy: try await api.copyFile(id: id, targetFolderId: targetId); ok += 1
                }
            } catch { fail += 1 }
        }
        if fail > 0 { error = String(localized: "\(ok) OK, \(fail) fehlgeschlagen") }
        selection.removeAll()
        editMode = .inactive
        await load()
    }

    // v1.10.70: Move/Copy/Rename/CreateFolder Perform-Helpers.
    // Alle laufen mit dem gleichen Muster: busy-Overlay an, API-Call,
    // Toast bei OK / Alert bei Fehler, Reload.
    private func performMove(fileId: UUID, targetId: UUID, targetPath: String) async {
        guard let api = auth.api else { return }
        busy = true; defer { busy = false }
        do {
            try await api.moveFile(id: fileId, targetFolderId: targetId)
            await load()
        } catch is CancellationError { /* Pull-Refresh/Task-Cancel — kein Fehler */ } catch let ex { error = ex.localizedDescription }
    }
    private func performCopy(fileId: UUID, targetId: UUID, targetPath: String) async {
        guard let api = auth.api else { return }
        busy = true; defer { busy = false }
        do {
            try await api.copyFile(id: fileId, targetFolderId: targetId)
            // v1.10.79: fehlender load() — vorher zeigte der Browser die
            // Kopie nur nach manuellem Refresh. Bei Kopie in denselben
            // Ordner (Duplikat) blieb es scheinbar wirkungslos.
            await load()
        } catch is CancellationError { /* Pull-Refresh/Task-Cancel — kein Fehler */ } catch let ex { error = ex.localizedDescription }
    }
    private func performRename(target: (kind: String, id: UUID, current: String)?, newName rawName: String) async {
        guard let api = auth.api, let r = target else { return }
        let newName = rawName.trimmingCharacters(in: .whitespaces)
        if newName.isEmpty || newName == r.current { return }
        busy = true; defer { busy = false }
        do {
            if r.kind == "folder" { try await api.renameFolder(id: r.id, newName: newName) }
            else { try await api.renameFile(id: r.id, newName: newName) }
            await load()
        } catch is CancellationError { /* Pull-Refresh/Task-Cancel — kein Fehler */ } catch let ex { error = ex.localizedDescription }
    }
    // v1.11.47: parent/name werden jetzt vom Aufrufer (dem "Anlegen"-Button)
    // übergeben statt hier erneut aus @State gelesen — siehe Kommentar am
    // Button. @State kann zwischen Tap und Task-Start bereits zurückgesetzt
    // worden sein.
    private func performCreateFolder(parent: UUID?, name rawName: String) async {
        guard let api = auth.api, let parent else { return }
        let name = rawName.trimmingCharacters(in: .whitespaces)
        if name.isEmpty { return }
        busy = true; defer { busy = false }
        do {
            _ = try await api.createFolder(parentId: parent, name: name)
            await load()
        } catch is CancellationError { /* Pull-Refresh/Task-Cancel — kein Fehler */ } catch let ex { error = ex.localizedDescription }
    }

    /// v1.11.42 — direkter Upload aus der Dateien-App/iCloud in den gerade
    /// geöffneten Ordner. Gleiches Streaming-Muster wie SignaturesView's
    /// PDF-Picker (Security-Scoped-URL → Temp-Datei → `fromFile:`-Upload,
    /// hält auch große Dateien nicht komplett im RAM).
    private func handleFileUpload(_ result: Result<[URL], Error>) async {
        guard let api = auth.api, !uploadBusy else { return }
        let urls: [URL]
        do { urls = try result.get() } catch { return }
        guard !urls.isEmpty else { return }
        uploadBusy = true; busy = true
        // v2.1.0 (Codecheck): Upload-Schleife beim Wechsel in den Hintergrund
        // weiterlaufen lassen (iOS gewährt einige Zeit), statt sie mitten in
        // einer Datei einzufrieren.
        let bgTask = BackgroundTaskGuard(name: "NimShare-Upload")
        defer { uploadBusy = false; busy = false; bgTask.end() }
        var ok = 0, fail = 0
        for src in urls {
            let didStart = src.startAccessingSecurityScopedResource()
            defer { if didStart { src.stopAccessingSecurityScopedResource() } }
            let name = src.lastPathComponent
            // v2.1.0 (Codecheck A9): Temp-Kopie über TmpFile (Schutzklasse,
            // eigener UUID-Ordner, Aufräumen beim Start/Abmelden).
            let tmp = TmpFile.destinationURL(for: name)
            do {
                try FileManager.default.copyItem(at: src, to: tmp)
                TmpFile.applyProtection(at: tmp)
                defer { try? FileManager.default.removeItem(at: tmp.deletingLastPathComponent()) }
                let contentType = UTType(filenameExtension: (name as NSString).pathExtension)?.preferredMIMEType
                    ?? "application/octet-stream"
                _ = try await api.uploadFile(name: name, contentType: contentType,
                                              folderId: data?.currentFolderId, fromFile: tmp)
                ok += 1
            } catch { fail += 1 }
        }
        if fail > 0 { error = String(localized: "\(ok) hochgeladen, \(fail) fehlgeschlagen") }
        await load()
    }

    // Datei-Download via preview-url (Content-Disposition=attachment) →
    // System-Share-Sheet mit dem lokalen Temp-File. Der User kann direkt
    // "In Dateien sichern", "Auf Kamerarolle sichern" etc. wählen.
    private func downloadFile(_ f: FileItem) async {
        guard let api = auth.api else { return }
        busy = true; defer { busy = false }
        do {
            let r = try await api.previewUrl(fileId: f.id)
            guard let src = URL(string: r.url) else { throw ApiError.network("Bad URL") }
            // v1.10.79: TmpFile + iPad-safe Share-Sheet via zentralem Helper.
            // v2.1.0 (Codecheck): mit HTTP-Statusprüfung.
            let dest = try await TmpFile.download(from: src, filename: f.name)
            await MainActor.run { TmpFile.presentShareSheet(for: [dest]) }
        } catch is CancellationError { /* Pull-Refresh/Task-Cancel — kein Fehler */ } catch let ex { error = ex.localizedDescription }
    }
}

/// v1.10.66: Bottom-Sheet mit URL + Copy/Teilen. Reused für Share-Links
/// und Upload-Requests — beide zeigen dasselbe Ergebnis-Format.
struct LinkResultSheet: View {
    @Environment(\.dismiss) private var dismiss
    let title: String
    let url: String

    var body: some View {
        VStack(spacing: 16) {
            Image(systemName: "link.circle.fill")
                .font(.system(size: 44))
                .foregroundStyle(Theme.cyan)
                .padding(.top, 20)
            Text(title).font(TFont.titleM).foregroundStyle(Theme.textPrimary).multilineTextAlignment(.center)
            TextField("", text: .constant(url))
                .textFieldStyle(.roundedBorder)
                .disabled(true)
                .padding(.horizontal, 20)
            HStack(spacing: 12) {
                Button {
                    UIPasteboard.general.string = url
                } label: {
                    Label("Kopieren", systemImage: "doc.on.doc")
                }
                .buttonStyle(.borderedProminent)
                .tint(Theme.navy)
                if let u = URL(string: url) {
                    ShareLink(item: u) {
                        Label("Teilen", systemImage: "square.and.arrow.up")
                    }
                    .buttonStyle(.bordered)
                    .tint(Theme.navy)
                }
            }
            Spacer()
        }
        .padding()
        .background(Theme.bgGradient.ignoresSafeArea())
        .toolbar {
            ToolbarItem(placement: .topBarTrailing) {
                Button("Fertig") { dismiss() }
            }
        }
    }
}

extension DirectShareSheet.Target: Identifiable {
    var id: String {
        switch self {
        case .file(let id): return "f-\(id)"
        case .folder(let id): return "d-\(id)"
        }
    }
}

/// v1.11.70 (redesign-Pilot): neue Optik — Format-Badge größer, Dateiname
/// OHNE Erweiterung (das Badge zeigt den Typ bereits, siehe QA-Checkliste
/// im Handoff), `⋯`-Button rechts öffnet dasselbe Menü wie der bestehende
/// Kontext-Menü-Long-Press (`onMenu`-Closure — Aufrufer übergibt weiterhin
/// `fileMenu(f)`, keine doppelte Logik). Business-Logik unverändert.
struct FileRowView<Menu: View>: View {
    let file: FileItem
    @ViewBuilder let onMenu: () -> Menu

    private var displayName: String {
        let stripped = (file.name as NSString).deletingPathExtension
        return stripped.isEmpty ? file.name : stripped
    }

    var body: some View {
        HStack(alignment: .center, spacing: 12) {
            FileFormatBadge(name: file.name, size: 34)
            VStack(alignment: .leading, spacing: 3) {
                Text(displayName)
                    .font(TFont.titleS)
                    .foregroundStyle(Theme.textPrimary)
                    .lineLimit(1)
                HStack(spacing: 8) {
                    Text(file.sizeBytes.formatted(.byteCount(style: .file)))
                        .font(TFont.caption).foregroundStyle(Theme.textSecondary)
                    if let owner = file.ownerName {
                        Text("· " + owner).font(TFont.caption).foregroundStyle(Theme.textSecondary).lineLimit(1)
                    }
                }
                if !file.tags.isEmpty || file.aiRiskFlag != nil {
                    HStack(spacing: 6) {
                        if let risk = file.aiRiskFlag {
                            Chip(verbatim: "⚠ " + risk, color: Theme.danger2, bg: Theme.danger2.opacity(0.12))
                        }
                        ForEach(file.tags.prefix(3), id: \.self) { tag in
                            Chip(verbatim: tag, color: Theme.cyan, bg: Theme.cyan.opacity(0.12))
                        }
                    }
                }
            }
            Spacer(minLength: 4)
            SwiftUI.Menu { onMenu() } label: {
                Image(systemName: "ellipsis")
                    .foregroundStyle(Theme.textTertiary)
                    .frame(width: 30, height: 30)
                    .contentShape(Rectangle())
            }
        }
        .padding(.vertical, 4)
    }
}

struct Chip: View {
    // v2.1.0 (Codecheck A2): feste Texte (LocalizedStringKey) werden übersetzt,
    // dynamische Werte (Tags, Rollen) über init(verbatim:) unverändert gezeigt.
    let label: Text
    let color: Color
    let bg: Color
    init(text: LocalizedStringKey, color: Color, bg: Color) {
        self.label = Text(text); self.color = color; self.bg = bg
    }
    init(verbatim: String, color: Color, bg: Color) {
        self.label = Text(verbatim: verbatim); self.color = color; self.bg = bg
    }
    var body: some View {
        label
            .font(.caption2.weight(.medium))
            .padding(.horizontal, 6).padding(.vertical, 2)
            .foregroundStyle(color)
            .background(bg)
            .clipShape(RoundedRectangle(cornerRadius: 4))
    }
}


/// v2.1.0 (Codecheck): kapselt `beginBackgroundTask`/`endBackgroundTask`.
/// `end()` ist idempotent; läuft die Zeit ab, beendet der Expiration-Handler
/// den Task selbst (sonst beendet iOS die App).
@MainActor
final class BackgroundTaskGuard {
    private var id: UIBackgroundTaskIdentifier = .invalid

    init(name: String) {
        id = UIApplication.shared.beginBackgroundTask(withName: name) { [weak self] in
            MainActor.assumeIsolated { self?.end() }
        }
    }

    func end() {
        guard id != .invalid else { return }
        UIApplication.shared.endBackgroundTask(id)
        id = .invalid
    }
}
