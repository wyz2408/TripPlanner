import SwiftUI

struct ModuleDetail: View {
    @EnvironmentObject var library: Library
    @Environment(\.dismiss) var dismiss
    let record: TripRecord
    let item, day: Field
    let save:(Field)throws -> Void
    @State private var editing: Draft?
    @State private var error: String?
    var latest: TripRecord { library.trips.first { $0.id == record.id } ?? record }
    var value: Field { latest.project["days"].list.flatMap { $0["items"].list }.first { $0.id == item.id } ?? item }
    func attempt(_ action:()throws -> Void) { do { try action() } catch { self.error = error.localizedDescription } }
    var body: some View {
        NavigationStack { List {
            Section(day["date"].text + " · " + day["city"].text) {
                Text(value.title).font(.title2.bold())
                let schedule = value.scheduleText
                if !schedule.isEmpty { Label(schedule,systemImage:"clock") }
                let lines = (try? Planner.shared.call("details",[latest.project,value]).text) ?? ""
                if !lines.isEmpty { Text(lines).textSelection(.enabled) }
                if let status = statuses[value["booking"].text] { LabeledContent("预订",value:status) }
                if value.map.keys.contains("cost") { Button("调整金额",systemImage:"yensign.circle") { edit(.amount) } }
            }
            if value["type"].text == "checklist" {
                Section("事项") { ForEach(value["checks"].list.indices,id:\.self) { i in
                    let check = value["checks"].list[i]
                    Button { attempt { var next = value, checks = next["checks"].list; checks[i]["done"] = .bool(!check["done"].flag); next["checks"] = .array(checks); try save(next) } } label:{
                        Label(check["text"].text,systemImage:check["done"].flag ? "checkmark.circle.fill" : "circle")
                    }
                } }
            }
        }.navigationTitle(types[value["type"].text] ?? "模块").navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement:.cancellationAction) { Button("关闭") { dismiss() } }; ToolbarItem(placement:.confirmationAction) { Button("编辑") { edit(.module) } } }
        }
        .sheet(item:$editing) { DraftView($0) }
        .alert("行程",isPresented:Binding(get:{ error != nil },set:{ if !$0 { error = nil } })) { Button("好") {} } message:{ Text(error ?? "") }
    }
    func edit(_ kind: EditKind) { editing = .init(kind:kind,value:value,day:day.id,project:latest.project,commit:save) }
}

