import XCTest
import PDFKit
@testable import TripPlanner

final class ExchangeTests: XCTestCase {
    var folder: URL!
    override func setUpWithError() throws {
        folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at:folder,withIntermediateDirectories:true)
    }
    override func tearDownWithError() throws { try FileManager.default.removeItem(at:folder) }

    func library(_ name:String) -> Library { Library(directory:folder.appendingPathComponent(name)) }
    func sample() throws -> TripRecord {
        let core = Planner.shared
        var p = try core.call("create",[.string("交换验证")])
        var day = try core.call("newDay",[.string("2026-12-01"),.string("东京")])
        var item = try core.call("newItem",[.string("transport"),p,day["id"]])
        var leg = try XCTUnwrap(item["legs"].list.first)
        leg["from"] = .string("东京"); leg["to"] = .string("大阪"); leg["service"] = .string("A1")
        item["legs"] = .array([leg]); day["items"] = .array([item]); p["days"] = .array([day])
        return TripRecord(project:p,baseline:p)
    }
    func edit(_ record:TripRecord, _ change:(inout Field) -> Void) -> TripRecord {
        var r = record, day = r.project["days"].list[0], item = day["items"].list[0]
        change(&item)
        day["items"] = .array([item]); r.project["days"] = .array([day])
        return r
    }
    func testExchangeCombinesRemoteServiceLocalFareAndReceipt() throws {
        let mobile = library("mobile"), desktopPackage = library("other")
        let original = try sample()
        XCTAssertNil(try mobile.review(original))
        let local = edit(original) { $0["cost"] = .object(["amount":.number(120),"basis":.string("total"),"currency":.string("CNY")]) }
        try mobile.save(local)
        let receipt = Data([1,2,3,4]), itemID = try XCTUnwrap(local.project.moduleIDs.first)
        try mobile.attach(receipt,name:"车票.jpg",item:itemID,to:local)
        let remote = edit(original) { item in
            var leg = item["legs"].list[0]; leg["service"] = .string("A2"); item["legs"] = .array([leg])
        }
        let source = try desktopPackage.export(remote)
        defer { try? FileManager.default.removeItem(at:source) }
        let incoming = try mobile.readPackage(source)
        let review = try XCTUnwrap(mobile.review(incoming))
        let merged = try XCTUnwrap(review.updated)
        try mobile.save(merged)
        let output = try mobile.export(merged)
        defer { try? FileManager.default.removeItem(at:output) }
        let readBack = try desktopPackage.readPackage(output)
        let i = readBack.project["days"].list[0]["items"].list[0]
        XCTAssertEqual(i["cost"]["amount"],.number(120))
        XCTAssertEqual(i["legs"].list[0]["service"],.string("A2"))
        let file = try XCTUnwrap(readBack.files.first)
        XCTAssertEqual(file.itemId,itemID)
        XCTAssertEqual(try Data(contentsOf:desktopPackage.blobs.appendingPathComponent(file.blob)),receipt)
        XCTAssertEqual(library("mobile").trips.first?.project,merged.project)
    }
    func testConflictOffersIndependentCopyAndLeavesLocalIntact() throws {
        let lib = library("library"), initial = try sample()
        let local = edit(initial) { $0["notes"] = .string("手机修改") }
        let other = edit(initial) { $0["notes"] = .string("电脑修改") }
        try lib.save(local)
        let review = try XCTUnwrap(lib.review(other))
        XCTAssertNil(review.updated)
        let id = try lib.copy(review.incoming)
        XCTAssertNotEqual(id,local.id)
        XCTAssertEqual(lib.trips.first { $0.id == local.id }?.project,local.project)
    }
    func testOrphanedReceiptPreventsReplacement() throws {
        let lib = library("library"), local = try sample()
        try lib.save(local)
        try lib.attach(Data([1]),name:"票.pdf",item:try XCTUnwrap(local.project.moduleIDs.first),to:local)
        var incoming = local
        incoming.project["days"] = .array([])
        let review = try XCTUnwrap(lib.review(incoming))
        XCTAssertNil(review.updated)
        XCTAssertEqual(lib.trips.first?.files.count,1)
    }
    func testInvalidInputDoesNotChangeLibrary() throws {
        let lib = library("library"), local = try sample()
        try lib.save(local)
        var invalid = local
        invalid.project["days"] = .array([.object([:])])
        XCTAssertThrowsError(try lib.save(invalid))
        XCTAssertEqual(library("library").trips.first?.project,local.project)
        let bad = folder.appendingPathComponent("bad.trippack")
        try Data([1,2]).write(to:bad)
        XCTAssertThrowsError(try lib.readPackage(bad))
        XCTAssertEqual(lib.trips.first?.project,local.project)
    }
    func testDesktopProducedArchiveAndAllPDFModes() throws {
        let url = try XCTUnwrap(Bundle(for:Self.self).url(forResource:"WindowsExchange",withExtension:"trippack"))
        let lib = library("desktop-fixture"), r = try lib.readPackage(url)
        XCTAssertEqual(r.project["days"].list.count,3)
        XCTAssertEqual(Budget(r.project).total,712)
        let receipt = try XCTUnwrap(r.files.first)
        XCTAssertEqual(receipt.name,"车票.txt")
        XCTAssertEqual(try Data(contentsOf:lib.blobs.appendingPathComponent(receipt.blob)),Data("offline receipt fixture".utf8))
        for mode in ["详细行程","行程总览","预算","预订"] {
            let output = try printPDF(r.project,mode,eachDay:true)
            defer { try? FileManager.default.removeItem(at:output) }
            let document = try XCTUnwrap(PDFDocument(url:output))
            XCTAssertGreaterThanOrEqual(document.pageCount,mode == "详细行程" ? 3 : 1)
            XCTAssertTrue(document.string?.contains(r.project.title) == true)
        }
    }
    func testConflictReplacementKeepsCompleteOriginal() throws {
        let lib = library("replace"), original = try sample(), id = try XCTUnwrap(original.project.moduleIDs.first)
        try lib.save(original)
        try lib.attach(Data([42]),name:"票.jpg",item:id,to:original)
        var incoming = original
        incoming.project["days"] = .array([])
        incoming.baseline = incoming.project
        try lib.replaceKeepingLocalCopy(incoming)
        let reopened = library("replace")
        XCTAssertEqual(reopened.trips.count,2)
        XCTAssertEqual(reopened.trips.first { $0.id == original.id }?.project,incoming.project)
        let copy = try XCTUnwrap(reopened.trips.first { $0.id != original.id })
        XCTAssertEqual(copy.project.moduleIDs,original.project.moduleIDs)
        XCTAssertEqual(copy.files.first?.itemId,id)
    }
    func testLocalInsertionRetainsItsPositionAlongsideRemoteEdit() {
        func item(_ id:String, _ note:String = "") -> Field { .object(["id":.string(id),"notes":.string(note)]) }
        var conflicts: [String] = []
        let result = Reconcile.merge(.array([item("A"),item("C")]),.array([item("A"),item("B"),item("C")]),
                                     .array([item("A","更新"),item("C")]),"items",&conflicts)
        XCTAssertEqual(result?.list.map(\.id),["A","B","C"])
        XCTAssertEqual(result?.list.first?["notes"],.string("更新"))
        XCTAssertTrue(conflicts.isEmpty)
    }
    func testRemovedReceiptStaysRemovedAfterImportingUnchangedPackage() throws {
        let lib = library("removed-receipt")
        let fixture = try XCTUnwrap(Bundle(for:Self.self).url(forResource:"WindowsExchange",withExtension:"trippack"))
        let incoming = try lib.readPackage(fixture)
        var local = incoming
        local.files.removeAll()
        try lib.save(local)
        let review = try XCTUnwrap(lib.review(incoming))
        XCTAssertEqual(try XCTUnwrap(review.updated).files.count,0)
    }
}

