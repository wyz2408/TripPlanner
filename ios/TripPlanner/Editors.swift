import SwiftUI

extension Binding where Value == Field {
    func key(_ name: String) -> Binding<Field> { Binding(get:{ wrappedValue[name] },set:{ wrappedValue[name] = $0 }) }
    func index(_ i: Int) -> Binding<Field> {
        Binding(get:{ wrappedValue.list.indices.contains(i) ? wrappedValue.list[i] : .null },set:{ v in
            var a = wrappedValue.list
            if a.indices.contains(i) { a[i] = v; wrappedValue = .array(a) }
        })
    }
    var string: Binding<String> { Binding<String>(get:{ wrappedValue.text },set:{ wrappedValue = .string($0) }) }
    var boolean: Binding<Bool> { Binding<Bool>(get:{ wrappedValue.flag },set:{ wrappedValue = .bool($0) }) }
}
struct Choice: View {
    let title: String
    @Binding var value: Field
    let options: [String]
    var labels: [String:String] = [:]
    var body: some View {
        Picker(title, selection:$value.string) { ForEach(options,id:\.self) { Text(labels[$0] ?? $0).tag($0) } }
    }
}
struct NumberInput: View {
    let title: String
    @Binding var value: Field
    var integer = false
    @State private var raw = ""
    var body: some View {
        LabeledContent(title) {
            TextField("选填",text:$raw).keyboardType(integer ? .numberPad : .decimalPad).multilineTextAlignment(.trailing)
        }
        .onAppear { raw = value.number.map { NSDecimalNumber(decimal:$0).stringValue } ?? "" }
        .onChange(of:raw) { _, s in
            if s.isEmpty { value = .null }
            else { value = decimalInput(s,integer:integer) }
        }
    }
}
private func decimalInput(_ raw:String, integer:Bool = false) -> Field {
    let separator = Locale.current.decimalSeparator ?? "."
    let text = raw.replacingOccurrences(of:separator,with:".")
    let pattern = integer ? "^[0-9]+$" : "^[0-9]+(?:[.][0-9]+)?$"
    guard text.range(of:pattern,options:.regularExpression) != nil,
          let number = Decimal(string:text,locale:Locale(identifier:"en_US_POSIX")) else { return .string(raw) }
    return .number(number)
}
struct DateField: View {
    let title: String
    @Binding var value: Field
    var clock = false
    static func formatter(_ clock: Bool, zone: TimeZone = .current) -> DateFormatter {
        let f = DateFormatter()
        f.locale = Locale(identifier:"en_US_POSIX"); f.timeZone = zone
        f.dateFormat = clock ? "HH:mm" : "yyyy-MM-dd"
        return f
    }
    var body: some View {
        let f = Self.formatter(clock)
        DatePicker(title, selection: Binding(get:{ f.date(from:value.text) ?? Date() },set:{ value = .string(f.string(from:$0)) }),
                   displayedComponents:clock ? .hourAndMinute : .date)
    }
}
struct OptionalDate: View {
    let title: String
    @Binding var value: Field
    var clock = false
    var body: some View {
        if value.text.isEmpty {
            Button("添加" + title) { value = .string(DateField.formatter(clock).string(from:Date())) }
        } else {
            HStack { DateField(title:title,value:$value,clock:clock); Button("清除") { value = .string("") }.buttonStyle(.borderless) }
        }
    }
}
struct CostEditor: View {
    @Binding var cost: Field
    let project: Field
    @State private var amount = ""
    var body: some View {
        let settings = project["settings"], money = settings["money"]
        LabeledContent("金额") { TextField("选填",text:$amount).keyboardType(.decimalPad).multilineTextAlignment(.trailing) }
            .onAppear { amount = cost["amount"].number.map { NSDecimalNumber(decimal:$0).stringValue } ?? "" }
            .onChange(of:amount) { _, s in
                if s.isEmpty { cost = .null }
                else {
                    if cost == .null { cost = .object(["basis":.string("person"),"count":.number(Decimal(settings["participants"].list.count)),"currency":money["currency"]]) }
                    cost["amount"] = decimalInput(s)
                }
            }
        if cost != .null {
            if settings["features"]["multiCurrency"].flag || cost["currency"] != money["currency"] {
                Choice(title:"币种",value:$cost.key("currency"),options:currencies + money["customCurrencies"].map.keys.sorted())
            }
            Choice(title:"计价",value:$cost.key("basis"),options:["person","total"],labels:["person":"每人","total":"合计"])
                .onChange(of:cost["basis"]) { _, basis in
                    var o = cost.map
                    o["count"] = basis.text == "person" ? .number(Decimal(settings["participants"].list.count)) : nil
                    cost = .object(o)
                }
            if cost["basis"].text == "person" && (settings["features"]["multiPeople"].flag || cost["count"].number != 1) {
                NumberInput(title:"计价人数",value:$cost.key("count"),integer:true)
            }
        }
    }
}
struct TimingEditor: View {
    @Binding var timing: Field
    var leg = false
    var body: some View {
        Picker("时间安排",selection:Binding<String>(get:{ timing["mode"].text },set:{ mode in
            var o: [String:Field] = ["mode":.string(mode)]
            if mode == "period" { o["label"] = .string("上午") }
            if mode == "duration" { o["minutes"] = .number(30) }
            if mode == "time" && !leg { o["start"] = .string(""); o["end"] = .string(""); o["endDayOffset"] = .number(0) }
            timing = .object(o)
        })) {
            Text("未安排").tag("none"); Text("具体时间").tag("time"); Text("时间段").tag("period")
            if leg { Text("时长").tag("duration") }
        }
        switch timing["mode"].text {
        case "period": TextField("时段，例如午后",text:$timing.key("label").string)
        case "duration": NumberInput(title:"分钟",value:$timing.key("minutes"),integer:true)
        case "time" where !leg:
            OptionalDate(title:"开始时间",value:$timing.key("start"),clock:true)
            OptionalDate(title:"结束时间",value:$timing.key("end"),clock:true)
            Picker("结束日期",selection:$timing.key("endDayOffset")) {
                ForEach(0..<3) { Text(["当天","次日","第三天"][$0]).tag(Field.number(Decimal($0))) }
            }
        default: EmptyView()
        }
    }
}
struct LegEditor: View {
    @Binding var leg: Field
    let project: Field
    let first: Bool
    let individualCost: Bool
    var body: some View {
        let modes = ["飞机","铁路","地铁","公交","步行","驾车","出租车","轮船","其他"]
        let disabled = ["步行","驾车","出租车"].contains(leg["mode"].text)
        Choice(title:"交通方式",value:$leg.key("mode"),options:modes)
            .onChange(of:disabled) { _, isDisabled in if isDisabled { leg["service"] = .string("") } }
        TextField("出发地点",text:$leg.key("from").string)
        TextField("到达地点",text:$leg.key("to").string)
        if !disabled { TextField("线路／航班／车次",text:$leg.key("service").string) }
        TextField("舱位／车厢／座位",text:$leg.key("seat").string)
        TimingEditor(timing:$leg.key("timing"),leg:true)
            .onChange(of:leg["timing"]["mode"]) { _, m in
                if m.text != "time" { leg["departure"]["time"] = .string(""); leg["arrival"]["time"] = .string("") }
            }
        ForEach(["departure","arrival"],id:\.self) { key in
            let label = key == "departure" ? "出发" : "到达"
            let days = project["days"].list
            Choice(title:label + "日",value:$leg.key(key).key("dayId"),options:days.map(\.id),
                   labels:Dictionary(uniqueKeysWithValues:days.map { ($0.id,$0["date"].text + " " + $0["city"].text) }))
                .disabled(first && key == "departure")
            if leg["timing"]["mode"].text == "time" {
                OptionalDate(title:label + "时间",value:$leg.key(key).key("time"),clock:true)
                if project["settings"]["features"]["multiTimezone"].flag || leg[key]["zone"] != project["settings"]["timeZone"] {
                    Choice(title:label + "时区",value:$leg.key(key).key("zone"),options:zones)
                }
            }
        }
        if individualCost { CostEditor(cost:$leg.key("cost"),project:project) }
    }
}
struct ModuleForm: View {
    @Binding var item: Field
    let project: Field
    let day: String
    @State private var individual = true
    var body: some View {
        let kind = item["type"].text
        if kind == "transport" {
            Section {
                Toggle("分别填写各程金额",isOn:$individual).disabled(item["cost"] != .null || item["legs"].list.contains { $0["cost"] != .null })
            }.onAppear { individual = item["cost"] == .null }
            ForEach(item["legs"].list.indices,id:\.self) { i in
                Section("第 \(i + 1) 程") {
                    LegEditor(leg:$item.key("legs").index(i),project:project,first:i == 0,individualCost:individual)
                    if i > 0 { Button("删除此程",role:.destructive) { var a = item["legs"].list; a.remove(at:i); item["legs"] = .array(a) } }
                }
            }
            Button("添加下一程") {
                if let next = try? Planner.shared.call("newLeg",[project,.string(day),item["legs"].list.last ?? .null]) {
                    item["legs"] = .array(item["legs"].list + [next])
                }
            }
        } else {
            Section(types[kind] ?? "模块") {
                if kind == "stay" {
                    TextField("住宿地点",text:$item.key("place").string)
                    let places = (try? Planner.shared.call("rememberedStays",[project,.string(day)]).list) ?? []
                    if !places.isEmpty { Menu("已用住宿地点") { ForEach(places.map(\.text),id:\.self) { s in Button(s) { item["place"] = .string(s) } } } }
                    Choice(title:"行动",value:$item.key("action"),options:["入住","退房","回酒店"])
                        .onChange(of:item["action"]) { _, action in
                            var o = item.map
                            if action.text == "入住" {
                                o["cost"] = .some(.null); o["booking"] = .string("unknown"); o["reservation"] = .string("")
                                o["bookingInfo"] = try? Planner.shared.call("emptyInfo",[])
                            } else { for key in ["cost","booking","reservation","bookingInfo"] { o.removeValue(forKey:key) } }
                            item = .object(o)
                        }
                } else {
                    TextField("名称",text:$item.key("name").string)
                    TextField("地点",text:$item.key("location").string)
                }
            }
            Section("时间") { TimingEditor(timing:$item.key("schedule")) }
        }
        if kind == "checklist" {
            Section("事项") {
                ForEach(item["checks"].list.indices,id:\.self) { i in
                    HStack {
                        TextField("事项",text:$item.key("checks").index(i).key("text").string)
                        Toggle("已完成",isOn:$item.key("checks").index(i).key("done").boolean).labelsHidden()
                    }
                }.onDelete { var a = item["checks"].list; a.remove(atOffsets:$0); item["checks"] = .array(a) }
                Button("添加事项") { item["checks"] = .array(item["checks"].list + [.object(["text":.string(""),"done":.bool(false)])]) }
            }
        }
        if item.map.keys.contains("cost") && !(kind == "transport" && individual) {
            Section("金额") { CostEditor(cost:$item.key("cost"),project:project) }
        }
        if item.map.keys.contains("booking") {
            Section("预订与预约") {
                Choice(title:"预订状态",value:$item.key("booking"),options:["unknown","none","pending","booked"],labels:statuses)
                TextField("预约说明",text:$item.key("reservation").string,axis:.vertical)
                ForEach(["provider","confirmation","contact","link"],id:\.self) { k in
                    TextField(["provider":"预订平台","confirmation":"确认号","contact":"联系方式","link":"预订链接"][k]!,text:$item.key("bookingInfo").key(k).string)
                }
                OptionalDate(title:"截止日期",value:$item.key("bookingInfo").key("deadline"))
            }
        }
        Section("备注") { TextField("备注",text:$item.key("notes").string,axis:.vertical) }
    }
}

struct ProjectForm: View {
    @Binding var p: Field
    @State private var code = ""
    @State private var currencyName = ""
    var body: some View {
        let s = $p.key("settings"), money = s.key("money")
        Section("基本信息") {
            TextField("项目名称",text:$p.key("name").string)
            TextField("简介",text:$p.key("description").string)
            TextField("项目备注",text:$p.key("notes").string,axis:.vertical)
            Choice(title:"默认时区",value:s.key("timeZone"),options:zones)
            Picker("起始编号",selection:s.key("dayStart")) { Text("Day 0").tag(Field.number(0)); Text("Day 1").tag(Field.number(1)) }
        }
        Section("同行人员") {
            let people = s.key("participants")
            ForEach(people.wrappedValue.list.indices,id:\.self) { i in TextField("姓名",text:people.index(i).key("name").string) }
                .onDelete { var a = people.wrappedValue.list; a.remove(atOffsets:$0); people.wrappedValue = .array(a) }
            Button("增加一人") { people.wrappedValue = .array(people.wrappedValue.list + [.object(["id":.string(UUID().uuidString),"name":.string("")])]) }
        }
        Section("规划选项") {
            ForEach(["multiCurrency","multiTimezone","multiPeople","budget"],id:\.self) { k in
                Toggle(["multiCurrency":"多币种","multiTimezone":"多时区","multiPeople":"多人同行","budget":"启用预算"][k]!,isOn:s.key("features").key(k).boolean)
            }
        }
        Section("预算与汇率") {
            let codes = currencies + money.wrappedValue["customCurrencies"].map.keys.sorted()
            Choice(title:"项目币种",value:money.key("currency"),options:codes)
            NumberInput(title:"预算上限（人民币）",value:money.key("budget"))
            ForEach(codes.filter { $0 != "CNY" },id:\.self) { c in
                NumberInput(title:"1 \(c) 折合人民币",value:Binding(get:{ money.wrappedValue["rates"][c] },set:{ n in
                    var rates = money.wrappedValue["rates"].map; rates[c] = n == .null ? nil : n; money.wrappedValue["rates"] = .object(rates)
                }))
            }
            ForEach(money.wrappedValue["customCurrencies"].map.keys.sorted(),id:\.self) { c in
                LabeledContent(c) { TextField("币种名称",text:money.key("customCurrencies").key(c).string) }
            }.onDelete { offsets in
                let keys = money.wrappedValue["customCurrencies"].map.keys.sorted()
                var custom = money.wrappedValue["customCurrencies"].map, rates = money.wrappedValue["rates"].map
                for index in offsets { custom.removeValue(forKey:keys[index]); rates.removeValue(forKey:keys[index]) }
                money.wrappedValue["customCurrencies"] = .object(custom)
                money.wrappedValue["rates"] = .object(rates)
            }
            TextField("自定义币种代码",text:$code).textInputAutocapitalization(.characters)
            TextField("币种名称",text:$currencyName)
            Button("添加币种") { money.wrappedValue["customCurrencies"][code.uppercased()] = .string(currencyName); code = ""; currencyName = "" }
                .disabled(code.isEmpty || currencyName.isEmpty || codes.contains(code.uppercased()))
        }
        if !s.wrappedValue["stayPlaces"].list.isEmpty {
            Section("已用住宿地点") {
                let places = s.key("stayPlaces")
                ForEach(places.wrappedValue.list.indices,id:\.self) { i in TextField("住宿地点",text:places.index(i).string) }
                    .onDelete { var a = places.wrappedValue.list; a.remove(atOffsets:$0); places.wrappedValue = .array(a) }
            }
        }
    }
}

