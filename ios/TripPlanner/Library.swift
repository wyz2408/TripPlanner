import Foundation
import SwiftUI
import CryptoKit
struct TripRecord: Codable, Identifiable {
    var project: Field
    var baseline: Field?
    var id: String { project.id }
}
struct ImportReview: Identifiable {
    let id = UUID()
    let incoming: TripRecord
    let updated: TripRecord?
    let warnings: [String]
}

enum Reconcile {
    static func merge(_ base: Field?, _ local: Field?, _ remote: Field?, _ path: String, _ conflicts: inout [String]) -> Field? {
        if local == remote || remote == base { return local }
        if local == base { return remote }
        if case .object(let b)? = base, case .object(let l)? = local, case .object(let r)? = remote {
            var result: [String: Field] = [:]
            for key in Set(b.keys).union(l.keys).union(r.keys) {
                result[key] = merge(b[key], l[key], r[key], path + "/" + key, &conflicts)
            }
            return .object(result)
        }
        if case .array(let b)? = base, case .array(let l)? = local, case .array(let r)? = remote {
            if [b,l,r].allSatisfy({ $0.allSatisfy { !$0.id.isEmpty } && Set($0.map(\.id)).count == $0.count }) {
                let bi = b.map(\.id), li = l.map(\.id), ri = r.map(\.id)
                let common = Set(bi).intersection(li).intersection(ri)
                let order = { (ids: [String]) in ids.filter(common.contains) }
                if order(li) != order(bi) && order(ri) != order(bi) && order(li) != order(ri) { conflicts.append(path + " 排序") }
                let remoteOrder = order(li) == order(bi)
                var keys = remoteOrder ? ri : li
                var known = Set(keys)
                // Retain insertions next to their original neighbour even when the other side supplies the order.
                var nextSibling: String?
                for id in (remoteOrder ? li : ri).reversed() {
                    if known.insert(id).inserted {
                        let position = nextSibling.flatMap { keys.firstIndex(of:$0) } ?? keys.endIndex
                        keys.insert(id,at:position)
                    }
                    nextSibling = id
                }
                let maps = [b,l,r].map { Dictionary(uniqueKeysWithValues: $0.map { ($0.id,$0) }) }
                return .array(keys.compactMap { key in
                    let label = (maps[1][key] ?? maps[2][key])?.title ?? ""
                    return merge(maps[0][key], maps[1][key], maps[2][key], path + "/" + (label.isEmpty ? key : label), &conflicts)
                })
            }
            // Transport legs have no IDs. Match by position only when endpoints establish stable identity.
            let route = { (items: [Field]) in items.map { [$0["from"].text,$0["to"].text] } }
            if path.hasSuffix("/legs"), route(b) == route(l), route(b) == route(r), Set(route(b)).count == b.count {
                return .array(b.indices.compactMap { merge(b[$0], l[$0], r[$0], path + "/第\($0+1)程", &conflicts) })
            }
        }
        conflicts.append(path)
        return local
    }
}

final class Library: ObservableObject {
    @Published private(set) var trips: [TripRecord] = []
    @Published var message: String?
    let fm = FileManager.default
    let root: URL
    init(directory: URL = URL.applicationSupportDirectory.appendingPathComponent("Trips", isDirectory: true)) {
        root = directory
        do {
            try fm.createDirectory(at: root, withIntermediateDirectories: true)
            var directory = root, options = URLResourceValues()
            options.isExcludedFromBackup = true
            try directory.setResourceValues(options)
            for url in try fm.contentsOfDirectory(at: root, includingPropertiesForKeys: nil) where url.pathExtension == "json" {
                do { trips.append(try JSONDecoder().decode(TripRecord.self, from: Data(contentsOf: url))) }
                catch { message = "有行程无法读取，已保留其本地文件。" }
            }
            trips.sort { $0.project.title < $1.project.title }
        } catch { message = error.localizedDescription }
    }
    func run(_ action: () throws -> Void) { do { try action() } catch { message = error.localizedDescription } }
    func digest(_ data: Data) -> String { SHA256.hash(data: data).map { String(format:"%02x",$0) }.joined() }
    func path(_ id: String) -> URL { root.appendingPathComponent(digest(Data(id.utf8)) + ".json") }
    func save(_ record: TripRecord) throws {
        _ = try Planner.shared.data(record.project)
        try JSONEncoder().encode(record).write(to: path(record.id), options: .atomic)
        if let i = trips.firstIndex(where: { $0.id == record.id }) { trips[i] = record } else { trips.append(record) }
    }
    func remove(_ record: TripRecord) throws {
        try fm.removeItem(at: path(record.id))
        trips.removeAll { $0.id == record.id }
    }
    func review(_ incoming: TripRecord) throws -> ImportReview? {
        guard let local = trips.first(where: { $0.id == incoming.id }) else { try save(incoming); return nil }
        var conflicts: [String] = []
        guard var merged = Reconcile.merge(local.baseline, local.project, incoming.project, "行程", &conflicts) else { throw TripError("无法合并行程") }
        merged["days"] = .array(merged["days"].list.sorted { $0["date"].text < $1["date"].text })
        do { _ = try Planner.shared.data(merged) } catch { conflicts.append(error.localizedDescription) }
        var notes: [String] = []
        if local.project["settings"] != merged["settings"] { notes.append("更新项目设置") }
        let oldDays = Dictionary(uniqueKeysWithValues:local.project["days"].list.map { ($0.id,$0) })
        let newDays = Dictionary(uniqueKeysWithValues:merged["days"].list.map { ($0.id,$0) })
        for id in Set(oldDays.keys).union(newDays.keys).sorted() {
            let old = oldDays[id], new = newDays[id]
            guard old != new, let day = new ?? old else { continue }
            let prefix = day["date"].text + " · "
            let oldItems = old?["items"].list ?? [], newItems = new?["items"].list ?? []
            let prior = Dictionary(uniqueKeysWithValues:oldItems.map { ($0.id,$0) })
            if old == nil || new == nil { notes.append(prefix + (old == nil ? "新增行程日" : "移除行程日")) }
            else if old?["notes"] != new?["notes"] || old?["city"] != new?["city"] || old?["date"] != new?["date"] { notes.append(prefix + "更新行程日信息") }
            if oldItems.map(\.id) != newItems.map(\.id) && Set(oldItems.map(\.id)) == Set(newItems.map(\.id)) { notes.append(prefix + "更新模块顺序") }
            let remaining = Set(newItems.map(\.id))
            for i in oldItems where !remaining.contains(i.id) { notes.append(prefix + "移除「" + i.title + "」") }
            for i in newItems where prior[i.id] != i { notes.append(prefix + (prior[i.id] == nil ? "新增「" : "更新「") + i.title + "」") }
        }
        return ImportReview(incoming:incoming, updated:conflicts.isEmpty ? TripRecord(project:merged, baseline:incoming.project) : nil, warnings: notes + conflicts)
    }
    func replaceKeepingLocalCopy(_ incoming:TripRecord) throws {
        guard let local = trips.first(where:{ $0.id == incoming.id }) else { throw TripError("本地行程已移除") }
        let copyID = try copy(local)
        do { try save(incoming) }
        catch {
            if let copy = trips.first(where:{ $0.id == copyID }) { try? remove(copy) }
            throw error
        }
    }
    func copy(_ record: TripRecord) throws -> String {
        var next = record
        next.project["id"] = .string(UUID().uuidString)
        next.project["name"] = .string(String(record.project.title.prefix(90)) + "（副本）")
        next.baseline = nil
        try save(next)
        return next.id
    }
}

extension Library {
    func readTrip(_ url: URL) throws -> TripRecord {
        let access = url.startAccessingSecurityScopedResource()
        defer { if access { url.stopAccessingSecurityScopedResource() } }
        guard url.pathExtension.lowercased() == "trip" else { throw TripError("请选择 .trip 项目文件。") }
        guard (try url.resourceValues(forKeys:[.fileSizeKey]).fileSize ?? Int.max) <= 10 << 20 else { throw TripError("项目超过 10 MiB") }
        let project = try Planner.shared.read(Data(contentsOf:url))
        return .init(project:project, baseline:project)
    }
    func export(_ record: TripRecord) throws -> URL {
        let target = fm.temporaryDirectory.appendingPathComponent(UUID().uuidString + ".trip")
        try Planner.shared.data(record.project).write(to:target, options:.atomic)
        do {
            if var current = trips.first(where:{ $0.id == record.id }), current.baseline == nil {
                current.baseline = record.project
                try save(current)
            }
            return target
        } catch {
            try? fm.removeItem(at:target)
            throw error
        }
    }
}
