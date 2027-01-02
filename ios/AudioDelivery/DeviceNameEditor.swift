import SwiftUI

/// Keep the link stable if the selection or the source list changes during editing.
struct DeviceNameEdit: Identifiable {
    let link: String?
    let original: String
    let initial: String
    var id: String { link ?? "own" }

    init() {
        link = nil
        original = DeviceNames.defaultName
        let current = DeviceNames.own
        initial = current == original ? "" : current
    }

    init(link: String, original: String) {
        self.link = link
        self.original = original
        initial = DeviceNames.alias(link) ?? ""
    }

    func save(_ value: String) {
        let custom = value == original ? "" : value
        guard custom != initial else { return }
        if let link { DeviceNames.setAlias(custom, for: link) }
        else { DeviceNames.setOwn(custom) }
    }
}

struct DeviceNameEditor: View {
    let edit: DeviceNameEdit
    let accent: Color
    @Environment(\.dismiss) private var dismiss
    @FocusState private var focused: Bool
    @State private var draft: String

    init(edit: DeviceNameEdit, accent: Color) {
        self.edit = edit
        self.accent = accent
        _draft = State(initialValue: edit.initial)
    }

    private var name: String { draft.trimmingCharacters(in: .whitespacesAndNewlines) }
    private var valid: Bool { name.isEmpty || DeviceNames.valid(name) }

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 12) {
                    HStack {
                        TextField(edit.original, text: $draft)
                            .accessibilityLabel("Имя устройства")
                            .autocorrectionDisabled()
                            .focused($focused)
                            .submitLabel(.done)
                            .onSubmit { if valid { finish(name) } }
                        if !draft.isEmpty {
                            Button {
                                draft = ""
                                focused = true
                            } label: {
                                Image(systemName: "xmark.circle.fill").foregroundStyle(.secondary)
                                    .frame(width: 40, height: 44).contentShape(Rectangle())
                            }
                            .accessibilityLabel("Очистить имя")
                        }
                    }
                    .padding(.leading, 14).padding(.trailing, 4)
                    .frame(minHeight: 50)
                    .background(accent.opacity(0.065), in: RoundedRectangle(cornerRadius: 15))

                    if valid {
                        Text(edit.link == nil
                             ? "Это имя видно другим устройствам при поиске и подключении."
                             : "Это имя видно только на этом iPhone.")
                            .font(.subheadline).foregroundStyle(.secondary)
                    } else {
                        Text("Введите короткое имя без переносов строк и служебных символов. Максимум 32 символа.")
                            .font(.subheadline).foregroundStyle(.red)
                    }
                    if !edit.initial.isEmpty {
                        Button { finish("") } label: {
                            Label("Вернуть «\(edit.original)»", systemImage: "arrow.uturn.backward")
                                .multilineTextAlignment(.leading).frame(minHeight: 44)
                        }
                    }
                }
                .padding(.horizontal, 20).padding(.vertical, 12)
            }
            .navigationTitle(edit.link == nil ? "Имя этого iPhone" : "Переименовать")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Отмена") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Готово") { finish(name) }.disabled(!valid)
                }
            }
        }
        .tint(accent)
        .presentationDetents([.height(245), .large])
        .onAppear { focused = true }
    }

    private func finish(_ value: String) {
        edit.save(value)
        dismiss()
    }
}
