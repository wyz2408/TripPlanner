import Foundation
import SwiftUI
import CryptoKit
import ZIPFoundation

struct DocumentFile: Codable, Identifiable, Equatable {
    var id: String
    var itemId: String
    var name: String
    var added: String
    var blob: String
}
struct TripRecord: Codable, Identifiable {
    var project: Field
    var baseline: Field?
    var files: [DocumentFile] = []
    var baselineFiles: [DocumentFile]?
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
    var blobs: URL { root.appendingPathComponent("Files", isDirectory: true) }
    init(directory: URL = URL.applicationSupportDirectory.appendingPathComponent("Trips", isDirectory: true)) {
        root = directory
        do {
            try fm.createDirectory(at: blobs, withIntermediateDirectories: true)
            var directory = root, options = URLResourceValues()
            options.isExcludedFromBackup = true
            try directory.setResourceValues(options)
            for url in try fm.contentsOfDirectory(at: root, includingPropertiesForKeys: nil) where url.pathExtension == "json" {
                do { trips.append(try JSONDecoder().decode(TripRecord.self, from: Data(contentsOf: url))) }
                catch { message = "有行程无法读取，已保留其本地文件。" }
            }
            trips.sort { $0.project.title < $1.project.title }
            if message == nil { cleanBlobs() }
        } catch { message = error.localizedDescription }
    }
    func run(_ action: () throws -> Void) { do { try action() } catch { message = error.localizedDescription } }
    func digest(_ data: Data) -> String { SHA256.hash(data: data).map { String(format:"%02x",$0) }.joined() }
    func path(_ id: String) -> URL { root.appendingPathComponent(digest(Data(id.utf8)) + ".json") }
    func save(_ record: TripRecord) throws {
        _ = try Planner.shared.data(record.project)
        let moduleIDs = record.project.moduleIDs
        guard record.files.allSatisfy({ moduleIDs.contains($0.itemId) && fm.fileExists(atPath:blobs.appendingPathComponent($0.blob).path) }) else { throw TripError("附件或其所属模块缺失，无法保存更改。") }
        try JSONEncoder().encode(record).write(to: path(record.id), options: .atomic)
        if let i = trips.firstIndex(where: { $0.id == record.id }) { trips[i] = record } else { trips.append(record) }
    }
    func remove(_ record: TripRecord) throws {
        try fm.removeItem(at: path(record.id))
        trips.removeAll { $0.id == record.id }
        cleanBlobs()
    }
    func cleanBlobs() {
        // Only collect after every on-disk record can be decoded.
        guard let urls = try? fm.contentsOfDirectory(at: root, includingPropertiesForKeys: nil),
              let records = try? urls.filter({ $0.pathExtension == "json" }).map({ try JSONDecoder().decode(TripRecord.self, from: Data(contentsOf:$0)) }) else { return }
        let used = Set(records.flatMap { $0.files.map(\.blob) })
        for url in (try? fm.contentsOfDirectory(at: blobs, includingPropertiesForKeys: nil)) ?? [] where !used.contains(url.lastPathComponent) { try? fm.removeItem(at:url) }
    }
    func storeBlob(_ data: Data) throws -> String {
        guard data.count <= 50 << 20 else { throw TripError("单个附件不能超过 50 MiB") }
        let hash = digest(data), url = blobs.appendingPathComponent(hash)
        if !fm.fileExists(atPath:url.path) { try data.write(to:url, options:.atomic) }
        return hash
    }
    func attach(_ data: Data, name: String, item: String, to record: TripRecord) throws {
        guard record.files.filter({ $0.itemId == item }).count < 20, !name.isEmpty, name.utf16.count <= 260 else { throw TripError("附件名称过长或数量已达上限") }
        var next = record
        next.files.append(.init(id: UUID().uuidString, itemId:item, name:name, added:ISO8601DateFormatter().string(from:Date()), blob:try storeBlob(data)))
        try save(next)
    }
    func review(_ incoming: TripRecord) throws -> ImportReview? {
        guard let local = trips.first(where: { $0.id == incoming.id }) else { try save(incoming); return nil }
        var conflicts: [String] = []
        guard var merged = Reconcile.merge(local.baseline, local.project, incoming.project, "行程", &conflicts) else { throw TripError("无法合并行程") }
        merged["days"] = .array(merged["days"].list.sorted { $0["date"].text < $1["date"].text })
        var files: [DocumentFile] = []
        if incoming.baselineFiles == nil {
            // A plain .trip has no attachment inventory.
            files = local.files
        } else {
            let baseline = Dictionary(uniqueKeysWithValues:(local.baselineFiles ?? []).map { ($0.id,$0) })
            let ours = Dictionary(uniqueKeysWithValues:local.files.map { ($0.id,$0) })
            let theirs = Dictionary(uniqueKeysWithValues:incoming.files.map { ($0.id,$0) })
            let ids = local.files.map(\.id) + incoming.files.map(\.id).filter { ours[$0] == nil }
            for id in ids {
                let old = baseline[id], l = ours[id], r = theirs[id]
                if l == r || r == old { if let l { files.append(l) } }
                else if l == old { if let r { files.append(r) } }
                else { conflicts.append("附件：" + (l?.name ?? r?.name ?? id)) }
            }
        }
        for f in files where !merged.moduleIDs.contains(f.itemId) { conflicts.append("附件所属模块已删除：" + f.name) }
        if Dictionary(grouping:files, by:\.itemId).values.contains(where:{ $0.count > 20 }) { conflicts.append("合并后模块附件超过 20 份") }
        do { _ = try Planner.shared.data(merged) } catch { conflicts.append(error.localizedDescription) }
        let localFiles = local.files.filter { f in !incoming.files.contains(where: { $0.id == f.id }) }
        var notes = ["手机独有附件 \(localFiles.count) 份"]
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
        return ImportReview(incoming:incoming, updated:conflicts.isEmpty ? TripRecord(project:merged, baseline:incoming.project, files:files, baselineFiles:incoming.baselineFiles ?? local.baselineFiles) : nil, warnings: notes + conflicts)
    }
    func replaceKeepingLocalCopy(_ incoming:TripRecord) throws {
        guard let local = trips.first(where:{ $0.id == incoming.id }) else { throw TripError("本地行程已移除") }
        var replacement = incoming
        let ids = incoming.project.moduleIDs
        for file in local.files where ids.contains(file.itemId) && !replacement.files.contains(where:{ $0.id == file.id }) {
            if replacement.files.filter({ $0.itemId == file.itemId }).count < 20 { replacement.files.append(file) }
        }
        // The current record is replaced only after every local field and attachment has a durable copy.
        let copyID = try copy(local)
        do { try save(replacement) }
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
        next.baselineFiles = nil
        try save(next)
        return next.id
    }
}

private struct Manifest: Codable {
    struct Attachment: Codable { let itemId, id, name, entry: String; let size: Int; let added: String }
    let format: String
    let version: Int
    let app, created, projectId, projectName: String
    let attachments: [Attachment]
    let historyEntries: Int
}
extension Library {
    func readPackage(_ url: URL) throws -> TripRecord {
        let access = url.startAccessingSecurityScopedResource()
        defer { if access { url.stopAccessingSecurityScopedResource() } }
        if url.pathExtension.lowercased() == "trip" {
            guard (try url.resourceValues(forKeys:[.fileSizeKey]).fileSize ?? Int.max) <= 10 << 20 else { throw TripError("项目超过 10 MiB") }
            let p = try Planner.shared.read(Data(contentsOf:url))
            return .init(project:p, baseline:p)
        }
        let archive = try Archive(url:url, accessMode:.read)
        var names = Set<String>()
        for entry in archive {
            guard names.count < 5000, names.insert(entry.path).inserted else { throw TripError("文件包目录无效") }
        }
        func data(_ path: String, _ max: Int) throws -> Data {
            guard let entry = archive[path], entry.type == .file, entry.uncompressedSize <= UInt64(max) else { throw TripError("文件缺失或过大：" + path) }
            var result = Data()
            let crc = try archive.extract(entry) { chunk in
                guard chunk.count <= max - result.count else { throw TripError("文件超出大小限制") }
                result.append(chunk)
            }
            guard crc == entry.checksum, result.count == Int(entry.uncompressedSize) else { throw TripError("文件校验失败") }
            return result
        }
        let manifest = try JSONDecoder().decode(Manifest.self, from:data("manifest.json",4 << 20))
        let p = try Planner.shared.read(data("project.trip",10 << 20))
        guard manifest.format == "trip-planner-package", manifest.version == 1, manifest.projectId == p.id else { throw TripError("整合包版本或项目标识不一致") }
        var files: [DocumentFile] = [], seen = Set<String>()
        let items = p.moduleIDs
        for a in manifest.attachments {
            let parts = a.entry.components(separatedBy:"/")
            guard parts.count == 2, parts[0] == "attachments", !["",".",".."].contains(parts[1]), !parts[1].contains("\\"),
                  items.contains(a.itemId), !a.name.isEmpty, a.name.utf16.count <= 260, seen.insert(a.id).inserted,
                  files.filter({ $0.itemId == a.itemId }).count < 20 else { throw TripError("附件记录无效") }
            let bytes = try data(a.entry,50 << 20)
            guard bytes.count == a.size else { throw TripError("附件长度不一致") }
            files.append(.init(id:a.id,itemId:a.itemId,name:a.name,added:a.added,blob:try storeBlob(bytes)))
        }
        return .init(project:p,baseline:p,files:files,baselineFiles:files)
    }
    func writePackage(_ record: TripRecord) throws -> URL {
        let target = fm.temporaryDirectory.appendingPathComponent(UUID().uuidString + ".trippack")
        var complete = false
        defer { if !complete { try? fm.removeItem(at:target) } }
        let archive = try Archive(url:target,accessMode:.create)
        func put(_ data: Data, _ path: String) throws {
            try archive.addEntry(with:path,type:.file,uncompressedSize:Int64(data.count),compressionMethod:.deflate) { position,size in
                data.subdata(in:Int(position)..<(Int(position) + size))
            }
        }
        try put(Planner.shared.data(record.project), "project.trip")
        var attachments: [Manifest.Attachment] = []
        for f in record.files {
            let source = blobs.appendingPathComponent(f.blob)
            let entry = "attachments/" + UUID().uuidString
            try archive.addEntry(with:entry,fileURL:source,compressionMethod:.deflate)
            attachments.append(.init(itemId:f.itemId,id:f.id,name:f.name,entry:entry,size:try source.resourceValues(forKeys:[.fileSizeKey]).fileSize ?? 0,added:f.added))
        }
        let m = Manifest(format:"trip-planner-package",version:1,app:"旅行规划 iPhone",created:ISO8601DateFormatter().string(from:Date()),projectId:record.id,projectName:record.project.title,attachments:attachments,historyEntries:0)
        try put(try JSONEncoder().encode(m), "manifest.json")
        complete = true
        return target
    }
    func markExported(_ record:TripRecord) throws {
        guard var current = trips.first(where:{ $0.id == record.id }), current.baseline == nil || current.baselineFiles == nil else { return }
        current.baseline = current.baseline ?? record.project
        current.baselineFiles = current.baselineFiles ?? record.files
        try save(current)
    }
    func export(_ record:TripRecord) throws -> URL {
        let url = try writePackage(record)
        do { try markExported(record); return url }
        catch { try? fm.removeItem(at:url); throw error }
    }
}

