import Foundation
import JavaScriptCore

struct TripError: LocalizedError {
    let message: String
    init(_ message: String) { self.message = message }
    var errorDescription: String? { message }
}

// Value semantics keep an editor draft isolated until the complete project passes validation.
enum Field: Codable, Hashable {
    case object([String: Field]), array([Field]), string(String), number(Decimal), bool(Bool), null

    init(from decoder: Decoder) throws {
        let c = try decoder.singleValueContainer()
        if c.decodeNil() { self = .null }
        else if let b = try? c.decode(Bool.self) { self = .bool(b) }
        else if let n = try? c.decode(Decimal.self) { self = .number(n) }
        else if let s = try? c.decode(String.self) { self = .string(s) }
        else if let a = try? c.decode([Field].self) { self = .array(a) }
        else { self = .object(try c.decode([String: Field].self)) }
    }
    func encode(to encoder: Encoder) throws {
        var c = encoder.singleValueContainer()
        switch self {
        case .array(let a): try c.encode(a)
        case .object(let o): try c.encode(o)
        case .string(let s): try c.encode(s)
        case .number(let n): try c.encode(n)
        case .bool(let b): try c.encode(b)
        case .null: try c.encodeNil()
        }
    }
    var map: [String: Field] { if case .object(let o) = self { return o }; return [:] }
    var list: [Field] { if case .array(let a) = self { return a }; return [] }
    var text: String { if case .string(let s) = self { return s }; return "" }
    var number: Decimal? { if case .number(let n) = self { return n }; return nil }
    var flag: Bool { self == .bool(true) }
    var id: String { self["id"].text }
    subscript(_ key: String) -> Field {
        get { map[key] ?? .null }
        set { var o = map; o[key] = newValue; self = .object(o) }
    }
    var title: String {
        if self["type"].text == "transport" {
            return self["legs"].list.flatMap { [$0["from"].text, $0["to"].text] }
                .reduce(into: [String]()) { if $0.last != $1 { $0.append($1) } }.joined(separator: " → ")
        }
        return self["type"].text == "stay" ? self["place"].text : self["name"].text
    }
    var moduleIDs: Set<String> { Set(self["days"].list.flatMap { $0["items"].list.map(\.id) }) }
    var scheduleText: String {
        if self["type"].text == "transport", let leg = self["legs"].list.first {
            switch leg["timing"]["mode"].text {
            case "period": return leg["timing"]["label"].text
            case "time": return leg["departure"]["time"].text
            default: return ""
            }
        }
        let schedule = self["schedule"]
        switch schedule["mode"].text {
        case "period": return schedule["label"].text
        case "time":
            let range = [schedule["start"].text,schedule["end"].text].filter { !$0.isEmpty }.joined(separator:" — ")
            let offset = schedule["endDayOffset"].number ?? 0
            return range + (offset > 0 ? "（+\(offset)天）" : "")
        default: return ""
        }
    }
    func json() throws -> String { String(decoding: try JSONEncoder().encode(self), as: UTF8.self) }
}

let types = ["activity":"景点与活动", "transport":"交通", "stay":"住宿", "meal":"餐饮", "note":"自由备注", "checklist":"事项清单"]
let kindOrder = ["activity","transport","stay","meal","note","checklist"]
let statuses = ["unknown":"未设置","none":"无需预订","pending":"待预订","booked":"已预订"]
let zones = ["Asia/Shanghai","Asia/Tokyo","Europe/London","Europe/Paris","Asia/Singapore","America/New_York","America/Los_Angeles","Pacific/Auckland","UTC"]
let currencies = ["CNY","JPY","GBP","USD","EUR","HKD","NZD"]

// The same offline contract and time-zone rules are bundled in the web and iPhone targets.
final class Planner {
    static let shared = Planner()
    private let js = JSContext()!
    private let lock = NSLock()
    private init() {
        let uuid: @convention(block) () -> String = { UUID().uuidString }
        let length: @convention(block) (String) -> Int = { $0.utf8.count }
        let host: @convention(block) (String) -> String = { URL(string: $0)?.host ?? "" }
        js.setObject(uuid, forKeyedSubscript: "nativeUUID" as NSString)
        js.setObject(length, forKeyedSubscript: "nativeLength" as NSString)
        js.setObject(host, forKeyedSubscript: "nativeHost" as NSString)
        for resource in ["Host","model"] {
            if let url = Bundle.main.url(forResource:resource,withExtension:"js"),
               let code = try? String(contentsOf:url,encoding:.utf8) { js.evaluateScript(code,withSourceURL:url) }
        }
    }
    func call(_ method: String, _ arguments: [Field]) throws -> Field {
        let raw = try Field.array(arguments).json()
        lock.lock()
        defer { lock.unlock() }
        js.exception = nil
        let result = js.objectForKeyedSubscript("tripInvoke")?.call(withArguments:[method,raw])
        if let error = js.exception { throw TripError(error.toString() ?? "行程数据无效") }
        guard let result, !result.isUndefined, let string = result.toString() else { throw TripError("行程数据处理失败") }
        return try JSONDecoder().decode(Field.self, from: Data(string.utf8))
    }
    func read(_ data: Data) throws -> Field {
        guard data.count <= 10 << 20, let raw = String(data: data, encoding: .utf8) else { throw TripError("项目文件过大或编码无效") }
        _ = try call("read", [.string(raw)])
        let envelope = try JSONDecoder().decode(Field.self, from: data)
        var project = envelope["project"]
        if envelope["version"].number == 4 {
            project["days"] = .array(project["days"].list.map { day in
                var day = day
                day["items"] = .array(day["items"].list.map { item in
                    var item = item
                    if item.map["booking"] != nil && item.map["bookingInfo"] == nil { item["bookingInfo"] = .object(Dictionary(uniqueKeysWithValues: ["provider","confirmation","contact","link","deadline"].map { ($0, Field.string("")) })) }
                    return item
                })
                return day
            })
        }
        return project
    }
    func data(_ p: Field) throws -> Data {
        _ = try call("write", [p])
        return try JSONEncoder().encode(Field.object(["format":.string("trip-planner"), "version":.number(5), "project":p]))
    }
}

