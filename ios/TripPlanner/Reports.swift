import SwiftUI
import Charts
import UIKit
import CoreText
import PDFKit

struct Expense: Identifiable {
    let id: Int
    let date, kind, title, currency: String
    let amount: Decimal
    let yuan: Decimal?
}
struct Budget {
    let rows: [Expense]
    let totals: [String:Decimal]
    let total: Decimal?
    init(_ project: Field) {
        let rates = project["settings"]["money"]["rates"]
        var lines: [Expense] = []
        let days = project["days"].list
        let dates = Dictionary(uniqueKeysWithValues:days.map { ($0.id,$0["date"].text) })
        func append(_ c: Field, _ date:String, _ kind:String, _ title:String) {
            guard let amount = c["amount"].number else { return }
            var raw = amount * (c["count"].number ?? 1), value = Decimal()
            NSDecimalRound(&value,&raw,2,.plain)
            let cur = c["currency"].text
            let rate: Decimal? = cur == "CNY" ? 1 : rates[cur].number
            lines.append(.init(id:lines.count,date:date,kind:kind,title:title,currency:cur,amount:value,yuan:value == 0 ? 0 : rate.map { value * $0 }))
        }
        for day in days { for item in day["items"].list {
            append(item["cost"],day["date"].text,item["type"].text,item.title)
            for leg in item["legs"].list {
                append(leg["cost"],dates[leg["departure"]["dayId"].text] ?? day["date"].text,"transport",leg["from"].text + " → " + leg["to"].text)
            }
        } }
        rows = lines
        totals = Dictionary(grouping:lines,by:\.currency).mapValues { $0.reduce(0) { $0 + $1.amount } }
        total = lines.contains { $0.yuan == nil } ? nil : lines.compactMap(\.yuan).reduce(0,+)
    }
}
func moneyText(_ number:Decimal?,_ currency:String = "CNY") -> String {
    guard let number else { return "缺少汇率" }
    return currency + " " + number.formatted(.number.precision(.fractionLength(2)))
}
struct Report: View {
    let project: Field
    let mode: String
    @State private var status = ""
    @State private var kind = ""
    var body: some View {
        List {
            if mode == "预算" {
                let b = Budget(project)
                Section("计划费用") {
                    Text(moneyText(b.total)).font(.largeTitle.bold()).monospacedDigit()
                    if let limit = project["settings"]["money"]["budget"].number {
                        LabeledContent("预算上限",value:moneyText(limit))
                        LabeledContent("剩余预算",value:moneyText(b.total.map { limit - $0 }))
                    }
                    ForEach(b.totals.keys.sorted(),id:\.self) { c in LabeledContent(c,value:moneyText(b.totals[c],c)) }
                }
                Section("费用分类 · 人民币") {
                    let grouped = Dictionary(grouping:b.rows,by:\.kind)
                    if b.total != nil && !b.rows.isEmpty {
                        Chart(kindOrder,id:\.self) { k in
                            SectorMark(angle:.value("金额",NSDecimalNumber(decimal:grouped[k,default:[]].compactMap(\.yuan).reduce(0,+)).doubleValue),innerRadius:.ratio(0.62))
                                .foregroundStyle(accents[k] ?? .blue)
                        }.frame(height:180)
                    }
                    ForEach(kindOrder,id:\.self) { k in amounts(types[k]!,grouped[k,default:[]]) }
                }
                Section("每日费用 · 人民币") {
                    let dates = project["days"].list.map { $0["date"].text }
                    let grouped = Dictionary(grouping:b.rows,by:\.date)
                    if b.total != nil {
                        Chart(dates,id:\.self) { d in BarMark(x:.value("日期",d),y:.value("金额",NSDecimalNumber(decimal:grouped[d,default:[]].compactMap(\.yuan).reduce(0,+)).doubleValue)) }
                            .chartXAxis(.hidden).frame(height:150)
                    }
                    ForEach(dates,id:\.self) { d in amounts(d,grouped[d,default:[]]) }
                }
                Section("逐项明细") { ForEach(b.rows) { r in amounts(r.title,[r]) } }
            } else {
                Section {
                    Picker("状态",selection:$status) { Text("全部").tag(""); ForEach(["pending","booked","none","unknown"],id:\.self) { Text(statuses[$0]!).tag($0) } }
                    Picker("类别",selection:$kind) { Text("全部").tag(""); ForEach(kindOrder,id:\.self) { Text(types[$0]!).tag($0) } }
                }
                ForEach(project["days"].list,id:\.id) { day in
                    let items = day["items"].list.filter { $0.map["booking"] != nil && (status.isEmpty ? ["booked","pending"].contains($0["booking"].text) : status == $0["booking"].text) && (kind.isEmpty || kind == $0["type"].text) }
                    if !items.isEmpty {
                        Section(day["date"].text) { ForEach(items,id:\.id) { i in
                            DisclosureGroup(i.title) {
                                Text(statuses[i["booking"].text] ?? "")
                                Text((try? Planner.shared.call("details",[project,i,.bool(false),.bool(false)]).text) ?? "").textSelection(.enabled)
                            }
                        } }
                    }
                }
            }
        }.navigationTitle(mode)
    }
    func amounts(_ title:String,_ rows:[Expense]) -> some View {
        DisclosureGroup {
            ForEach(Dictionary(grouping:rows,by:\.currency).keys.sorted(),id:\.self) { c in
                Text(moneyText(rows.filter { $0.currency == c }.map(\.amount).reduce(0,+),c))
            }
        } label:{ LabeledContent(title,value:moneyText(rows.contains { $0.yuan == nil } ? nil : rows.compactMap(\.yuan).reduce(0,+))) }
    }
}

// Core Text fragments the attributed document on actual glyph boundaries, including long Chinese notes.
func printPDF(_ p:Field,_ mode:String,costs:Bool = true,notes:Bool = true,eachDay:Bool = false) throws -> URL {
    let document = NSMutableAttributedString(string:"")
    var breaks: [Int] = []
    let ink = UIColor(red:0.09,green:0.16,blue:0.25,alpha:1)
    let accent = UIColor(red:0.16,green:0.36,blue:0.62,alpha:1)
    func line(_ s:String,_ size:CGFloat = 11,_ bold:Bool = false,_ color:UIColor? = nil,_ space:CGFloat = 4) {
        if s.isEmpty { return }
        let para = NSMutableParagraphStyle(); para.paragraphSpacing = space; para.lineSpacing = 2
        document.append(NSAttributedString(string:s + "\n",attributes:[.font:UIFont.systemFont(ofSize:size,weight:bold ? .semibold : .regular),.foregroundColor:color ?? ink,.paragraphStyle:para]))
    }
    line(p.title,26,true); line(mode,13,true,accent,12)
    if mode == "预算" {
        let budget = Budget(p)
        line("计划费用  " + moneyText(budget.total),18,true)
        for c in budget.totals.keys.sorted() { line(moneyText(budget.totals[c],c)) }
        for d in p["days"].list {
            let rows = budget.rows.filter { $0.date == d["date"].text }
            if !rows.isEmpty { line(d["date"].text + "  " + d["city"].text,15,true,accent) }
            for r in rows { line(r.title + "    " + moneyText(r.amount,r.currency) + "    折合 " + moneyText(r.yuan)) }
        }
    } else {
        let details = mode == "行程总览" ? Field.null : try Planner.shared.call("reportDetails",[p,.bool(costs && mode != "预订"),.bool(notes)])
        var firstDay = true
        for day in p["days"].list {
            let items = day["items"].list.filter { mode != "预订" || ["pending","booked"].contains($0["booking"].text) }
            if mode == "预订" && items.isEmpty { continue }
            if eachDay && !firstDay { breaks.append(document.length) }
            firstDay = false
            line(day["date"].text + "  " + day["city"].text,17,true,accent)
            if notes && mode != "预订" { line(day["notes"].text) }
            for i in items {
                let clock = i.scheduleText
                line([clock,types[i["type"].text] ?? "",i.title].filter { !$0.isEmpty }.joined(separator:"   "),12,true)
                if mode != "行程总览" {
                    if mode == "预订" { line(statuses[i["booking"].text] ?? "") }
                    line(details[i.id].text)
                    for c in i["checks"].list { line((c["done"].flag ? "☑ " : "☐ ") + c["text"].text) }
                }
            }
        }
    }
    let url = FileManager.default.temporaryDirectory.appendingPathComponent(mode + "-" + UUID().uuidString + ".pdf")
    let setter = CTFramesetterCreateWithAttributedString(document)
    var complete = false
    try UIGraphicsPDFRenderer(bounds:CGRect(x:0,y:0,width:595,height:842)).writePDF(to:url) { ctx in
        var start = 0, page = 0
        while start < document.length {
            ctx.beginPage(); page += 1
            let cg = ctx.cgContext
            let attrs: [NSAttributedString.Key:Any] = [.font:UIFont.systemFont(ofSize:9),.foregroundColor:ink]
            (p.title as NSString).draw(in:CGRect(x:40,y:20,width:490,height:18),withAttributes:attrs)
            ("\(mode)   ·   \(page)" as NSString).draw(at:CGPoint(x:40,y:810),withAttributes:attrs)
            cg.setFillColor(accent.cgColor); cg.fill(CGRect(x:40,y:38,width:515,height:1))
            cg.saveGState(); cg.textMatrix = .identity; cg.translateBy(x:0,y:842); cg.scaleBy(x:1,y:-1)
            let limit = breaks.first { $0 > start } ?? document.length
            let frame = CTFramesetterCreateFrame(setter,CFRange(location:start,length:limit-start),CGPath(rect:CGRect(x:40,y:52,width:515,height:738),transform:nil),nil)
            CTFrameDraw(frame,cg); cg.restoreGState()
            let count = CTFrameGetVisibleStringRange(frame).length
            guard count > 0 else { break }; start += count
        }
        complete = start == document.length
    }
    guard complete else { try? FileManager.default.removeItem(at:url); throw TripError("部分内容无法排入页面，请检查文本后重试。") }
    return url
}

struct PDFPreview: UIViewRepresentable {
    let url: URL
    func makeUIView(context: Context) -> PDFView {
        let view = PDFView()
        view.autoScales = true
        view.displayMode = .singlePageContinuous
        view.displayDirection = .vertical
        view.document = PDFDocument(url:url)
        return view
    }
    func updateUIView(_ uiView:PDFView,context:Context) {}
}
struct PDFExport: View {
    let project: Field
    @State private var mode = "详细行程"
    @State private var costs = true
    @State private var notes = true
    @State private var eachDay = false
    @State private var working = false
    @State private var file: ShareFile?
    @State private var sharing = false
    @State private var error: String?
    var body: some View {
        Form {
            Picker("文档类型",selection:$mode) { ForEach(["详细行程","行程总览","预算","预订"],id:\.self) { Text($0).tag($0) } }
            if mode == "详细行程" { Toggle("包含金额",isOn:$costs) }
            if mode != "预算" {
                Toggle("包含备注",isOn:$notes)
                Toggle("每个行程日另起一页",isOn:$eachDay)
            }
            Button { generate() } label:{
                if working { ProgressView("正在排版") } else { Label("生成并预览",systemImage:"doc.richtext") }
            }.disabled(working)
        }.navigationTitle("导出 PDF")
        .sheet(item:$file,onDismiss:{ sharing = false }) { output in
            NavigationStack {
                PDFPreview(url:output.url).navigationTitle(mode).navigationBarTitleDisplayMode(.inline)
                    .toolbar {
                        ToolbarItem(placement:.cancellationAction) { Button("关闭") { file = nil } }
                        ToolbarItem(placement:.primaryAction) { Button("分享或打印",systemImage:"square.and.arrow.up") { sharing = true } }
                    }
                    .sheet(isPresented:$sharing) { ShareView(url:output.url) }
            }.onDisappear { if file == nil { try? FileManager.default.removeItem(at:output.url) } }
        }
        .alert("导出失败",isPresented:Binding(get:{ error != nil },set:{ if !$0 { error = nil } })) { Button("好") {} } message:{ Text(error ?? "") }
    }
    func generate() {
        working = true
        let p = project, m = mode, c = costs, n = notes, e = eachDay
        Task {
            defer { working = false }
            do { let url = try await Task.detached(priority:.userInitiated) { try printPDF(p,m,costs:c,notes:n,eachDay:e) }.value
                file = ShareFile(url:url)
            } catch { self.error = error.localizedDescription }
        }
    }
}

