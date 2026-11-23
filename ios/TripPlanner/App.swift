import SwiftUI
import UniformTypeIdentifiers

extension UTType {
    static let itinerary = UTType(importedAs:"app.tripplanner.trip")
    static let tripPackage = UTType(importedAs:"app.tripplanner.trippack")
}
struct ShareFile: Identifiable { let id = UUID(); let url: URL }
struct ShareView: UIViewControllerRepresentable {
    let url: URL
    func makeUIViewController(context: Context) -> UIActivityViewController { UIActivityViewController(activityItems:[url],applicationActivities:nil) }
    func updateUIViewController(_ uiViewController: UIActivityViewController,context: Context) {}
}
@main struct TripPlannerApp: App {
    @StateObject private var library = Library()
    var body: some Scene { WindowGroup { Home().environmentObject(library).environment(\.locale,Locale(identifier:"zh_CN")) } }
}
struct Home: View {
    @EnvironmentObject var library: Library
    @AppStorage("currentTrip") var current = ""
    @State private var importing = false
    @State private var reading = false
    @State private var review: ImportReview?
    @State private var creating = false
    @State private var name = ""
    @State private var remove: TripRecord?
    @State private var search = ""
    var body: some View {
        NavigationStack {
            if let trip = library.trips.first(where:{ $0.id == current }) {
                Timeline(record:trip, back:{ current = "" }).id(trip.id)
            } else {
                List {
                    if library.trips.isEmpty {
                        ContentUnavailableView("随身行程",systemImage:"map",description:Text("从文件导入旅行整合包，或新建一段行程。"))
                    }
                    ForEach(library.trips) { trip in
                        let hits = search.isEmpty ? [] : trip.project["days"].list.flatMap { $0["items"].list }.filter { ($0.title + ((try? $0.json()) ?? "")).localizedCaseInsensitiveContains(search) }
                        if search.isEmpty || trip.project.title.localizedCaseInsensitiveContains(search) || !hits.isEmpty {
                            Button { current = trip.id } label: {
                                VStack(alignment:.leading,spacing:6) {
                                    Text(trip.project.title).font(.headline)
                                    Text(hits.first?.title ?? "\(trip.project["days"].list.count) 个行程日").foregroundStyle(.secondary).font(.subheadline)
                                }
                            }.swipeActions { Button("删除",role:.destructive) { remove = trip } }
                        }
                    }
                }
                .navigationTitle("行程").searchable(text:$search,prompt:"搜索项目、地点或确认号")
                .toolbar {
                    Button("导入",systemImage:"square.and.arrow.down") { importing = true }
                    Button("新建",systemImage:"plus") { name = ""; creating = true }
                }
            }
        }
        .disabled(reading)
        .overlay { if reading { ProgressView("正在读取行程").padding().background(.regularMaterial,in:RoundedRectangle(cornerRadius:14)) } }
        .fileImporter(isPresented:$importing,allowedContentTypes:[.tripPackage,.itinerary]) { result in library.run { receive(try result.get()) } }
        .onOpenURL { receive($0) }
        .alert("新建行程",isPresented:$creating) {
            TextField("行程名称",text:$name)
            Button("创建") { library.run {
                let p = try Planner.shared.call("create",[.string(name)])
                try library.save(.init(project:p)); current = p.id
            } }.disabled(name.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty)
            Button("取消",role:.cancel) {}
        }
        .confirmationDialog("删除此行程及其本地附件？",isPresented:Binding(get:{ remove != nil },set:{ if !$0 { remove = nil } }),titleVisibility:.visible) {
            Button("删除行程",role:.destructive) { if let remove { library.run { try library.remove(remove) } } }
        }
        .sheet(item:$review,onDismiss:{ library.cleanBlobs() }) { r in
            NavigationStack { List {
                Section(r.incoming.project.title) { ForEach(Array(r.warnings.enumerated()),id:\.offset) { Text($0.element) } }
                if let merged = r.updated {
                    Button("更新已有行程") { library.run { try library.save(merged); current = merged.id; review = nil } }
                } else {
                    Text("两端的修改有冲突。采用文件版本时，手机当前的行程和票据会先保存为独立副本。")
                    Button("采用文件版本，另存手机原稿") {
                        library.run { try library.replaceKeepingLocalCopy(r.incoming); current = r.incoming.id; review = nil }
                    }
                }
                Button("保留为副本") { library.run { current = try library.copy(r.incoming); review = nil } }
            }.navigationTitle("再次导入").toolbar { Button("取消") { review = nil } } }
        }
        .alert("旅行规划",isPresented:Binding(get:{ library.message != nil },set:{ if !$0 { library.message = nil } })) { Button("好") {} } message:{ Text(library.message ?? "") }
    }
    func receive(_ url: URL) {
        guard !reading && review == nil else { library.message = "请先完成当前导入。"; return }
        reading = true
        let store = library
        Task {
            defer { reading = false }
            do {
                let imported = try await Task.detached(priority:.userInitiated) { try store.readPackage(url) }.value
                review = try store.review(imported)
                if review == nil { current = imported.id }
            } catch { store.cleanBlobs(); store.message = error.localizedDescription }
        }
    }
}

enum EditKind { case project, day, module, amount }
struct Draft: Identifiable {
    let id = UUID()
    let kind: EditKind
    let value: Field
    let day: String
    let project: Field
    let commit: (Field) throws -> Void
}
struct DraftView: View {
    let draft: Draft
    @State private var value: Field
    @State private var error: String?
    @Environment(\.dismiss) var dismiss
    init(_ draft: Draft) { self.draft = draft; _value = State(initialValue:draft.value) }
    var body: some View {
        NavigationStack { Form {
            switch draft.kind {
            case .project: ProjectForm(p:$value)
            case .day:
                DateField(title:"日期",value:$value.key("date"))
                TextField("城市",text:$value.key("city").string)
                TextField("当天备注",text:$value.key("notes").string,axis:.vertical)
            case .module: ModuleForm(item:$value,project:draft.project,day:draft.day)
            case .amount:
                if value["type"].text == "transport" && value["cost"] == .null {
                    ForEach(value["legs"].list.indices,id:\.self) { i in Section("第 \(i + 1) 程") { CostEditor(cost:$value.key("legs").index(i).key("cost"),project:draft.project) } }
                } else { CostEditor(cost:$value.key("cost"),project:draft.project) }
            }
        }.navigationTitle(draft.kind == .project ? "项目设置" : draft.kind == .day ? "行程日" : draft.kind == .amount ? "调整金额" : types[value["type"].text] ?? "模块")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement:.cancellationAction) { Button("取消") { dismiss() } }
                ToolbarItem(placement:.confirmationAction) { Button("保存") {
                    do { try draft.commit(value); dismiss() } catch { self.error = error.localizedDescription }
                } }
            }
        }.interactiveDismissDisabled(value != draft.value)
        .alert("无法保存",isPresented:Binding(get:{ error != nil },set:{ if !$0 { error = nil } })) { Button("好") {} } message:{ Text(error ?? "") }
    }
}
let accents: [String:Color] = ["activity":.green,"transport":.blue,"stay":.purple,"meal":.orange,"note":.teal,"checklist":.indigo]
struct Timeline: View {
    @EnvironmentObject var library: Library
    @Environment(\.scenePhase) var phase
    let record: TripRecord
    let back: () -> Void
    @State private var selected = ""
    @State private var editing = false
    @State private var draft: Draft?
    @State private var share: ShareFile?
    @State private var packing = false
    @State private var deletion: Field?
    @State private var detail: Field?
    @State private var query = ""
    @State private var undo: [TripRecord] = []
    @State private var redo: [TripRecord] = []
    var p: Field { record.project }
    var days: [Field] { p["days"].list }
    var day: Field { days.first { $0.id == selected } ?? days.first ?? .null }
    var body: some View {
        List {
            if !days.isEmpty {
                Section {
                    Picker("行程日",selection:$selected) {
                        ForEach(days,id:\.id) { d in Text(dayLabel(d) + " · " + d["date"].text + " · " + d["city"].text).tag(d.id) }
                    }
                    if !day["notes"].text.isEmpty { Text(day["notes"].text).foregroundStyle(.secondary) }
                }
            }
            Section {
                if query.isEmpty {
                    ForEach(day["items"].list,id:\.id) { item in row(item) }
                        .onMove { from,to in library.run {
                            var items = day["items"].list; items.move(fromOffsets:from,toOffset:to)
                            var d = day; d["items"] = .array(items); try putDay(d)
                        } }
                } else {
                    ForEach(days,id:\.id) { d in
                        ForEach(d["items"].list.filter { ((try? $0.json()) ?? "").localizedCaseInsensitiveContains(query) },id:\.id) { item in
                            Button { selected = d.id; detail = item } label: { VStack(alignment:.leading) { Text(item.title); Text(d["date"].text).font(.caption) } }
                        }
                    }
                }
                if day != .null && editing { Menu("添加模块",systemImage:"plus.circle") { choices } }
                if day == .null { Button("添加第一个行程日",systemImage:"calendar.badge.plus") { editDay(new:true) } }
            } header:{ if day != .null { Text(dayLabel(day) + "  " + day["city"].text).font(.title3.bold()).textCase(nil) } }
        }
        .navigationTitle(p.title).navigationBarTitleDisplayMode(.inline)
        .environment(\.editMode,.constant(editing ? .active : .inactive))
        .searchable(text:$query,prompt:"地点、车次、确认号")
        .toolbar {
            ToolbarItem(placement:.topBarLeading) { Button("行程列表",systemImage:"map",action:back) }
            ToolbarItemGroup(placement:.topBarTrailing) {
                Button(editing ? "完成" : "编辑行程") { editing.toggle() }
                Menu {
                    if editing {
                        Button("项目设置") { draft = Draft(kind:.project,value:p,day:selected,project:p,commit:{ try persist($0) }) }
                        Button("添加行程日") { editDay(new:true) }
                        if day != .null {
                            Button("编辑当天") { editDay(new:false) }
                            Button("删除行程日",role:.destructive) { deletion = day }
                        }
                        Button("撤销") { restore(previous:true) }.disabled(undo.isEmpty)
                        Button("重做") { restore(previous:false) }.disabled(redo.isEmpty)
                    }
                    if p["settings"]["features"]["budget"].flag { NavigationLink("预算") { Report(project:p,mode:"预算") } }
                    NavigationLink("预订汇总") { Report(project:p,mode:"预订") }
                    NavigationLink("导出 PDF") { PDFExport(project:p) }
                    Button("分享旅行整合包") { exportPackage() }.disabled(packing)
                    Button("复制行程") { library.run { _ = try library.copy(record); back() } }
                } label:{ Image(systemName:"ellipsis.circle") }
            }
        }
        .onAppear { if selected.isEmpty { resume() } }
        .onChange(of:phase) { _, phase in if phase == .active { resume() } }
        .task(id:p["settings"]["timeZone"].text) {
            var calendar = Calendar(identifier:.gregorian)
            calendar.timeZone = TimeZone(identifier:p["settings"]["timeZone"].text) ?? .current
            while !Task.isCancelled, let next = calendar.dateInterval(of:.day,for:Date())?.end {
                do { try await Task.sleep(for:.seconds(max(1,next.timeIntervalSinceNow))) } catch { return }
                if phase == .active { resume() }
            }
        }
        .onChange(of:selected) { _, id in UserDefaults.standard.set(id,forKey:"day." + p.id) }
        .sheet(item:$draft) { DraftView($0) }
        .overlay { if packing { ProgressView("正在整理附件").padding().background(.regularMaterial,in:RoundedRectangle(cornerRadius:14)) } }
        .sheet(item:$share) { file in ShareView(url:file.url).onDisappear { try? FileManager.default.removeItem(at:file.url) } }
        .sheet(isPresented:Binding(get:{ detail != nil },set:{ if !$0 { detail = nil } })) {
            if let id = detail?.id, let item = day["items"].list.first(where:{ $0.id == id }) {
                ModuleDetail(record:record,item:item,day:day,save:{ try putItem($0,day:day.id) })
            }
        }
        .confirmationDialog("删除后将一并移除此处的附件",isPresented:Binding(get:{ deletion != nil },set:{ if !$0 { deletion = nil } }),titleVisibility:.visible) {
            Button("确认删除",role:.destructive) { if let value = deletion { library.run {
                var next = p
                if value.map["items"] != nil { next["days"] = .array(days.filter { $0.id != value.id }); try persist(next); selected = next["days"].list.first?.id ?? "" }
                else { var d = day; d["items"] = .array(d["items"].list.filter { $0.id != value.id }); try putDay(d) }
            } } }
        }
    }
    @ViewBuilder var choices: some View {
        ForEach(kindOrder,id:\.self) { kind in Button(types[kind]!) { library.run {
            let item = try Planner.shared.call("newItem",[.string(kind),p,.string(day.id)])
            editItem(item)
        } } }
    }
    func row(_ item: Field) -> some View {
        let kind = item["type"].text
        return Button { if editing { editItem(item) } else { detail = item } } label:{
            HStack(spacing:12) {
                RoundedRectangle(cornerRadius:2).fill(accents[kind] ?? .blue).frame(width:4)
                VStack(alignment:.leading,spacing:4) {
                    HStack { Text(types[kind] ?? ""); Spacer(); Text(item.scheduleText) }.font(.caption).foregroundStyle(.secondary)
                    Text(item.title).font(.headline).foregroundStyle(.primary)
                    if !item["location"].text.isEmpty { Text(item["location"].text).font(.subheadline).foregroundStyle(.secondary) }
                }
            }.padding(.vertical,5)
        }.contextMenu {
            Button("编辑模块") { editItem(item) }
            Button("复制模块") { library.run { try duplicateItem(item) } }
            Menu("移动到其他日期") { ForEach(days.filter { $0.id != day.id },id:\.id) { d in Button(d["date"].text) { library.run { try move(item,to:d) } } } }
            Menu("转换类型") { ForEach(kindOrder.filter { $0 != kind },id:\.self) { k in Button(types[k]!) { library.run {
                var next = try Planner.shared.call("newItem",[.string(k),p,.string(day.id)])
                next["id"] = item["id"]; next["notes"] = item["notes"]
                for field in ["cost","booking","bookingInfo","reservation","schedule","location"] where next.map[field] != nil && item.map[field] != nil { next[field] = item[field] }
                if kind == "transport" && next.map["cost"] != nil {
                    let fares = item["legs"].list.compactMap { leg in leg["cost"] == .null ? nil : leg["cost"] }
                    if !fares.isEmpty {
                        let sums = Dictionary(grouping:fares,by:{ $0["currency"].text }).mapValues { group in
                            group.reduce(Decimal.zero) { sum, fare in
                                var n = (fare["amount"].number ?? 0) * (fare["count"].number ?? 1), rounded = Decimal()
                                NSDecimalRound(&rounded,&n,2,.plain)
                                return sum + rounded
                            }
                        }
                        var amount = Decimal.zero
                        let currency = sums.count == 1 ? sums.keys.first! : "CNY"
                        for (code,sum) in sums {
                            let rate = (currency == code || sum == 0) ? Decimal(1) : p["settings"]["money"]["rates"][code].number
                            guard let rate else { throw TripError("请先补全 " + code + " 汇率，再转换交通模块。") }
                            amount += sum * rate
                        }
                        var rounded = Decimal(); NSDecimalRound(&rounded,&amount,2,.plain)
                        next["cost"] = .object(["currency":.string(currency),"basis":.string("total"),"amount":.number(rounded)])
                    }
                }
                if k != "transport" { next[k == "stay" ? "place" : "name"] = .string(item.title) }
                editItem(next)
            } } } }
            Button("删除模块",role:.destructive) { deletion = item }
        }
    }
    func resume() {
        let today = DateField.formatter(false,zone:TimeZone(identifier:p["settings"]["timeZone"].text) ?? .current).string(from:Date())
        let last = UserDefaults.standard.string(forKey:"day." + p.id)
        selected = (days.first { $0["date"].text == today } ?? days.first { $0.id == last } ?? days.first)?.id ?? ""
    }
    func dayLabel(_ d:Field) -> String {
        let df = DateField.formatter(false,zone:TimeZone(secondsFromGMT:0)!)
        guard let first = days.first, let start = df.date(from:first["date"].text), let date = df.date(from:d["date"].text) else { return "" }
        return "Day " + String(Int(date.timeIntervalSince(start) / 86400) + NSDecimalNumber(decimal:p["settings"]["dayStart"].number ?? 1).intValue)
    }
    func exportPackage() {
        guard !packing else { return }
        packing = true
        let store = library, snapshot = record
        Task {
            defer { packing = false }
            do {
                let url = try await Task.detached(priority:.userInitiated) { try store.writePackage(snapshot) }.value
                do { try store.markExported(snapshot); share = ShareFile(url:url) }
                catch { try? FileManager.default.removeItem(at:url); throw error }
            } catch { store.message = error.localizedDescription }
        }
    }
    func persist(_ project: Field,adding files:[DocumentFile] = []) throws {
        guard let current = library.trips.first(where:{ $0.id == record.id }), current.project == record.project else { throw TripError("行程已更新，请重新打开编辑。") }
        var next = current
        let ids = project.moduleIDs
        next.project = project; next.files.removeAll { !ids.contains($0.itemId) }; next.files.append(contentsOf:files)
        try library.save(next)
        undo = Array((undo + [current]).suffix(20)); redo = []
    }
    func duplicateItem(_ item:Field) throws {
        var next = p, a = days, copy = item
        guard let i = a.firstIndex(where:{ $0.id == day.id }),
              let at = a[i]["items"].list.firstIndex(where:{ $0.id == item.id }) else { throw TripError("模块已移除") }
        copy["id"] = .string(UUID().uuidString)
        var items = a[i]["items"].list
        items.insert(copy,at:at+1); a[i]["items"] = .array(items); next["days"] = .array(a)
        let files = record.files.filter { $0.itemId == item.id }.map { file in
            var f = file; f.id = UUID().uuidString; f.itemId = copy.id; return f
        }
        try persist(next,adding:files)
    }
    func restore(previous:Bool) {
        guard let next = previous ? undo.last : redo.last else { return }
        library.run { try library.save(next)
            if previous { undo.removeLast(); redo.append(record) } else { redo.removeLast(); undo.append(record) }
            if !next.project["days"].list.contains(where:{ $0.id == selected }) { selected = next.project["days"].list.first?.id ?? "" }
        }
    }
    func putDay(_ d: Field,remembering place:String? = nil) throws {
        var next = p, a = days
        if let i = a.firstIndex(where:{ $0.id == d.id }) { a[i] = d } else { a.append(d) }
        next["days"] = .array(a.sorted { $0["date"].text < $1["date"].text })
        if let place, !place.isEmpty {
            let places = next["settings"]["stayPlaces"].list.filter { $0.text != place } + [.string(place)]
            next["settings"]["stayPlaces"] = .array(Array(places.suffix(500)))
        }
        try persist(next); selected = d.id
    }
    func putItem(_ item: Field,day id:String) throws {
        guard var d = days.first(where:{ $0.id == id }) else { throw TripError("行程日已移除") }
        var a = d["items"].list
        if let i = a.firstIndex(where:{ $0.id == item.id }) { a[i] = item } else { a.append(item) }
        d["items"] = .array(a); try putDay(d,remembering:item["type"].text == "stay" ? item["place"].text : nil)
    }
    func editItem(_ item:Field) {
        let id = day.id
        draft = Draft(kind:.module,value:item,day:id,project:p,commit:{ try putItem($0,day:id) })
    }
    func editDay(new:Bool) { library.run {
        let date = try days.last.map { try Planner.shared.call("addDays",[$0["date"],.number(1)]).text } ?? DateField.formatter(false).string(from:Date())
        let d = new ? try Planner.shared.call("newDay",[.string(date),.string(day["city"].text)]) : day
        draft = Draft(kind:.day,value:d,day:d.id,project:p,commit:{ try putDay($0) })
    } }
    func move(_ item: Field,to target:Field) throws {
        var item = item, next = p, a = days
        if item["type"].text == "transport" {
            let df = DateField.formatter(false,zone:TimeZone(secondsFromGMT:0)!)
            let delta = Int(df.date(from:target["date"].text)!.timeIntervalSince(df.date(from:day["date"].text)!)/86400)
            var legs = item["legs"].list
            for i in legs.indices { for key in ["departure","arrival"] {
                guard let old = days.first(where:{ $0.id == legs[i][key]["dayId"].text }) else { throw TripError("关联日期无效") }
                let new = try Planner.shared.call("addDays",[old["date"],.number(Decimal(delta))])
                guard let d = days.first(where:{ $0["date"] == new }) else { throw TripError("请先添加换乘所需的行程日") }
                legs[i][key]["dayId"] = d["id"]
            } }; item["legs"] = .array(legs)
        }
        for i in a.indices {
            if a[i].id == day.id { a[i]["items"] = .array(a[i]["items"].list.filter { $0.id != item.id }) }
            if a[i].id == target.id { a[i]["items"] = .array(a[i]["items"].list + [item]) }
        }
        next["days"] = .array(a); try persist(next)
    }
}

