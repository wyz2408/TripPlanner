# 旅行规划 · TripPlanner

旅行规划是一款以 Windows 桌面端为主的离线行程编辑器。按天规划景点、交通、住宿和用餐，集中查看预算与预订，再导出适合在手机阅读或打印的行程单。项目以 `.trip` 文件保存，可手动在桌面端、网页版和 iPhone 版之间交换。

## 快速开始

| 平台 | 如何运行 | 当前状态 |
| --- | --- | --- |
| Windows | 用 Visual Studio 打开 [TripPlanner.sln](windows/TripPlanner.sln)，选择 `Trip.WinUI` 启动。已有本地发布文件时，可直接运行发布目录中的 `TripPlanner.WinUI.exe`。 | 主要开发与验证平台，使用 .NET 8 和 WinUI 3 |
| Web | 打开 [web/index.html](web/index.html)，或按[网页版说明](web/README.md)启动本地静态服务。 | 可编辑与交换项目，功能以各端说明为准 |
| iPhone | 在 Mac 上用 Xcode 打开 [TripPlanner.xcodeproj](ios/TripPlanner.xcodeproj)，选择 iOS 26 或更高版本的模拟器。 | 开发中，共享格式已验证，原生编译与真机运行仍待验收 |

首次使用 Windows 版，可以开始操作教程，也可以打开[杭州三日示例](reference/handoff/杭州三日示例.trip)查看时间线、预算和预订。若想保留示例原件，打开前先复制一份。

## Windows 版主要功能

- **每日行程**：按行程日组织六类模块，支持拖放排序、跨日移动、撤销与重做。交通可记录多程换乘、不同日期和时区，住宿可从当前项目中选用已填写的酒店名称。
- **预算与预订**：支持项目预算、自定义币种、汇率、按人或合计计价。预算可查看费用分类、每日费用和逐项明细。常用预订平台保存在软件设置中，供各项目共用。
- **导出**：右上角的「导出」可生成 PDF、`.ics` 日历或 `.trip` 项目。PDF 支持详细行程、行程总览和预算摘要，并提供连续滚动预览。
- **搜索和历史**：用 `Ctrl+F` 或 `Ctrl+K` 搜索所有已加载的项目。从侧栏「版本历史」选择项目，查看变更、命名快照或恢复旧版本。
- **外观和教程**：支持跟随系统、浅色、深色和自定义时间切换。可在设置中重新开始操作教程。

## 近期更新

| 更新 | 变化 |
| --- | --- |
| 项目文件 | 更新为 `.trip 6.1`。旧版 v4、v5、v6 可直接打开，保存时写为 6.1。已停止提供项目附件和整合包功能。 |
| 交通编辑 | 新增「多程交通」和「跨天交通」开关。单程使用全程总价，多程可选按程填写；切换时间安排时保留本次编辑中的草稿。 |
| 窗口与导出 | 版本历史移到侧栏，并增加项目选择页。右上角合并为「导出」菜单。PDF 交通卡片沿用编辑器的窄版布局。 |
| 编辑体验 | 修复卡片在视口边缘拖放时的抖动和越界残影。住宿地点选项随项目内容更新，预算明细不再重复展示分类总价。 |
| 定时外观 | 时间选择器改为紧凑的 24 小时格式，保存结果通过带进出动画的对话框显示。 |

## 数据与使用注意事项

- **Windows 数据随运行目录存放。** `data/` 保存工作区、设置和历史，`projects/` 保存软件新建的项目。Visual Studio 的调试输出目录也可能含真实数据。清理、重新发布或移动前，备份这两个目录，以及工作区引用的外部 `.trip` 文件。
- **各端通过文件手动交换。** `.trip` 携带行程、预算与预订信息。版本历史和软件设置保留在本机。旧附件不会随项目导出，迁移前请自行保留需要的票据和文件。
- **网页数据保存在当前浏览器。** 清除站点数据前先导出项目。在线汇率更新需要网络，软件已保存的汇率可离线使用。
- **日历导出需要具体时间。** 交通的每一程都需要出发时间。只有时段、时长或尚未安排的模块应先补填时间。
- 建议只在备份副本上尝试用旧客户端打开新版项目。格式版本高于当前客户端时，应用会提示升级。

## 构建与验证

在 Windows 上准备支持 .NET 8 的 Visual Studio 和 [.NET SDK 配置所指定的版本](windows/global.json)。先检出完整仓库，Windows 测试会读取 `reference/` 和 `web/`，iPhone 工程也引用网页端的数据模型。以下命令从仓库根目录执行，互操作测试需要本机安装 Node.js。

```powershell
Push-Location windows
dotnet restore TripPlanner.sln
dotnet build src/Trip.WinUI/Trip.WinUI.csproj -c Release
dotnet run --project tests/Trip.Tests -c Release -- ..
Pop-Location

node --test ios/TripPlannerTests/contract.test.cjs
```

Windows 发布命令、本机数据和更多功能见[桌面端说明](windows/README.md)。iOS 的 Node 测试只校验共享数据规则，模拟器、签名和真机验证见[iPhone 端说明](ios/README.md)。

## 仓库结构

| 路径 | 内容 |
| --- | --- |
| [windows/](windows/README.md) | WinUI 3 前端、共享业务逻辑、存储、PDF 和本地测试 |
| [web/](web/README.md) | 静态网页版与跨端共享的 JavaScript 数据模型 |
| [ios/](ios/README.md) | SwiftUI 工程与文件交换测试 |
| [reference/](reference/README.md) | 原版源码、交接资料和示例文件 |
| [docs/](docs/仓库维护说明.md) | 维护、备份和仓库整理说明 |
| [.github/workflows/](.github/workflows/) | 手动触发的 iPhone 构建流程 |

## 反馈与许可

提交问题时，请注明平台、应用版本、项目格式版本及复现步骤。可附截图或脱敏后的最小示例，避免上传包含真实姓名、行程或预订资料的文件。

仓库目前没有声明开源许可证。若需分发或复用源码，请先向维护者确认授权。
