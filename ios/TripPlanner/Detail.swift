import SwiftUI
import PhotosUI
import VisionKit
import QuickLook

struct CameraPhoto: UIViewControllerRepresentable {
    let finish: (Data?) -> Void
    func makeCoordinator() -> Coordinator { Coordinator(finish) }
    func makeUIViewController(context: Context) -> UIImagePickerController {
        let picker = UIImagePickerController()
        picker.sourceType = .camera
        picker.delegate = context.coordinator
        return picker
    }
    func updateUIViewController(_ controller: UIImagePickerController, context: Context) {}
    final class Coordinator: NSObject, UINavigationControllerDelegate, UIImagePickerControllerDelegate {
        let finish: (Data?) -> Void
        init(_ finish: @escaping (Data?) -> Void) { self.finish = finish }
        func imagePickerControllerDidCancel(_ picker: UIImagePickerController) { finish(nil) }
        func imagePickerController(_ picker: UIImagePickerController, didFinishPickingMediaWithInfo info: [UIImagePickerController.InfoKey:Any]) {
            finish((info[.originalImage] as? UIImage)?.jpegData(compressionQuality:0.9))
        }
    }
}

struct Scanner: UIViewControllerRepresentable {
    let finished: (Result<Data,Error>?) -> Void
    func makeCoordinator() -> Coordinator { Coordinator(finished) }
    func makeUIViewController(context: Context) -> VNDocumentCameraViewController {
        let camera = VNDocumentCameraViewController(); camera.delegate = context.coordinator; return camera
    }
    func updateUIViewController(_ uiViewController: VNDocumentCameraViewController,context: Context) {}
    final class Coordinator: NSObject,VNDocumentCameraViewControllerDelegate {
        let finish:(Result<Data,Error>?) -> Void
        init(_ finish:@escaping (Result<Data,Error>?) -> Void) { self.finish = finish }
        func documentCameraViewControllerDidCancel(_ controller: VNDocumentCameraViewController) { finish(nil) }
        func documentCameraViewController(_ controller: VNDocumentCameraViewController,didFailWithError error:Error) { finish(.failure(error)) }
        func documentCameraViewController(_ controller: VNDocumentCameraViewController,didFinishWith scan:VNDocumentCameraScan) {
            let pdf = UIGraphicsPDFRenderer(bounds:CGRect(x:0,y:0,width:595,height:842)).pdfData { ctx in
                for i in 0..<scan.pageCount {
                    autoreleasepool {
                        let image = scan.imageOfPage(at:i), size = image.size
                        let scale = min(595/size.width,842/size.height)
                        ctx.beginPage()
                        image.draw(in:CGRect(x:(595-size.width*scale)/2,y:(842-size.height*scale)/2,width:size.width*scale,height:size.height*scale))
                    }
                }
            }; finish(.success(pdf))
        }
    }
}
struct ModuleDetail: View {
    @EnvironmentObject var library: Library
    @Environment(\.dismiss) var dismiss
    let record: TripRecord
    let item, day: Field
    let save:(Field)throws -> Void
    @State private var editing: Draft?
    @State private var photo: PhotosPickerItem?
    @State private var scanning = false
    @State private var photographing = false
    @State private var importing = false
    @State private var preview: URL?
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
            Section("票据与附件") {
                ForEach(latest.files.filter { $0.itemId == item.id }) { file in
                    Button(file.name,systemImage:"paperclip") { attempt {
                        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
                        try FileManager.default.createDirectory(at:dir,withIntermediateDirectories:true)
                        let leaf = (file.name as NSString).lastPathComponent
                        guard !["",".","..","/"].contains(leaf) else { throw TripError("附件名无效") }
                        let dest = dir.appendingPathComponent(leaf)
                        try FileManager.default.copyItem(at:library.blobs.appendingPathComponent(file.blob),to:dest)
                        preview = dest
                    } }.swipeActions { Button("移除",role:.destructive) { attempt { var r = latest; r.files.removeAll { $0.id == file.id }; try library.save(r) } } }
                }
                PhotosPicker(selection:$photo,matching:.images) { Label("选择照片",systemImage:"photo") }
                if UIImagePickerController.isSourceTypeAvailable(.camera) { Button("拍摄照片",systemImage:"camera") { photographing = true } }
                if VNDocumentCameraViewController.isSupported { Button("扫描票据",systemImage:"document.viewfinder") { scanning = true } }
                Button("从文件添加",systemImage:"folder") { importing = true }
            }
        }.navigationTitle(types[value["type"].text] ?? "模块").navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement:.cancellationAction) { Button("关闭") { dismiss() } }; ToolbarItem(placement:.confirmationAction) { Button("编辑") { edit(.module) } } }
        }
        .sheet(item:$editing) { DraftView($0) }
        .sheet(isPresented:$scanning) { Scanner { result in scanning = false; if let result { attempt { try add(result.get(),"扫描票据.pdf") } } } }
        .fullScreenCover(isPresented:$photographing) { CameraPhoto { bytes in
            photographing = false
            if let bytes { attempt { try add(bytes,"旅行照片.jpg") } }
        }.ignoresSafeArea() }
        .quickLookPreview($preview)
        .fileImporter(isPresented:$importing,allowedContentTypes:[.data]) { result in attempt {
            let url = try result.get(), access = url.startAccessingSecurityScopedResource()
            defer { if access { url.stopAccessingSecurityScopedResource() } }
            guard (try url.resourceValues(forKeys:[.fileSizeKey]).fileSize ?? Int.max) <= 50 << 20 else { throw TripError("附件超过 50 MiB") }
            try add(Data(contentsOf:url),url.lastPathComponent)
        } }
        .task(id:photo) {
            guard let photo else { return }
            do {
                guard let bytes = try await photo.loadTransferable(type:Data.self) else { throw TripError("无法读取照片") }
                try add(bytes,"旅行照片." + (photo.supportedContentTypes.first?.preferredFilenameExtension ?? "jpg"))
            } catch { self.error = error.localizedDescription }
            self.photo = nil
        }
        .alert("附件与行程",isPresented:Binding(get:{ error != nil },set:{ if !$0 { error = nil } })) { Button("好") {} } message:{ Text(error ?? "") }
    }
    func edit(_ kind: EditKind) { editing = .init(kind:kind,value:value,day:day.id,project:latest.project,commit:save) }
    func add(_ data:Data,_ name:String) throws { try library.attach(data,name:name,item:item.id,to:latest) }
}

