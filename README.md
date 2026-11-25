# 旅行规划

离线旅行规划工具。Windows 版用于规划与编辑，iPhone 版用于旅行中查阅与修改；另有可独立使用的静态网页版。项目文件通过 .trip 或 .trippack 手动交换。

## 仓库目录

| 目录 | 内容 |
| --- | --- |
| [windows/](windows/README.md) | Windows 解决方案、源码、测试和互操作工具 |
| [ios/](ios/README.md) | iPhone SwiftUI 工程、资源和交换测试 |
| [web/](web/README.md) | 静态网页版；js/model.js 同时被 iOS 工程引用 |
| [docs/](docs/仓库维护说明.md) | 开发资料、仓库整理与 GitHub 上传说明 |
| [reference/](reference/README.md) | 历史源码、交接资料和测试示例 |
| .github/ | 手动触发的 iPhone 构建工作流 |

本地发布程序位于 `windows/artifacts/release/`，旧源码压缩包和本机启动配置位于 `.local/`，这些内容均不提交 Git。

## 各端入口

- **Windows**：.NET 8 / WinUI 3。打开 `windows/TripPlanner.sln`，启动项目选择 `Trip.WinUI`。
- **iPhone**：SwiftUI / iOS 26。在 Mac 的 Xcode 中打开 `ios/TripPlanner.xcodeproj`。
- **Web**：直接打开 `web/index.html`，无需构建。

请保留完整仓库结构：iOS 引用 `web/js/model.js`，Windows 测试依赖 `reference/` 和 `web/`。不要只上传 ios/ 或 windows/ 子目录。

## 数据与兼容性

- Windows 与网页版当前写出 .trip v6，可读取并升级 v4、v5。
- .trip 是纯项目文件；Windows 的 .trippack 整合包包含项目、附件及版本历史。
- Windows 导入已有项目 ID 的整合包时会创建副本。
- **iOS 尚未完成 v6 适配与验收**：Swift 代码仍包含 v5 写出逻辑，当前共享 JavaScript 模型已升级到 v6，3 项 Node 合同测试全部失败。修复并完成 Xcode、模拟器及真机验证前，不应依赖 iOS 与当前 Windows 版进行正式数据往返。

个人行程、运行数据、构建缓存、发布程序和签名材料已加入 .gitignore；仓库保留杭州示例和 Windows 交换测试包。

## 本地验证

在 Windows 的仓库根目录执行：

```powershell
Push-Location windows
dotnet restore TripPlanner.sln
dotnet build src/Trip.WinUI/Trip.WinUI.csproj -c Debug
dotnet run --project tests/Trip.Tests -c Release -- ..
Pop-Location

node --test ios/TripPlannerTests/contract.test.cjs
```

2026-11-25 目录整理后：Windows 测试 60 项通过；iOS Node 合同测试 3 项失败，整理前也存在相同失败。Node 测试不能替代 Swift 编译或真机验证。

上传 GitHub 前参阅[仓库维护说明](docs/仓库维护说明.md)。现有 iPhone 工作流只通过 workflow_dispatch 手动触发，生成的 IPA 未签名；本次整理没有执行远程构建或推送。
