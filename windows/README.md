# 旅行规划 · Windows 1.0.0

当前桌面应用采用 .NET 8 / WinUI 3。本目录包含 Windows 源码、测试和工具；以下命令均在仓库的 windows/ 目录中执行。完整解决方案为 `TripPlanner.sln`，Visual Studio 启动项目选择 `Trip.WinUI`。`Trip.App` 保留早期 WPF 前端及共享视图模型，当前交付程序不依赖它的界面。

## 运行

关闭旧窗口，运行 `artifacts/release/旅行规划/TripPlanner.WinUI.exe`。所有数据都保存在软件目录内：`data\`（工作区、版本历史、预订附件、临时预览）和 `projects\`（新建的项目文件），移动或备份时复制整个运行目录即可，重新发布时不要删除这两个文件夹。旧版保存在用户目录（`%LOCALAPPDATA%\TripPlanner.Native`、`文档\旅行规划`）的数据会在首次启动时自动迁移，旧文件移入回收站；项目使用 `.trip v6` 格式（v4、v5 文件可直接打开并自动升级，保存时写为 v6）；更旧的格式会明确拒绝打开，更新版本软件创建的文件会提示升级。 多程交通可分别保存费用；包含分程费用的项目应使用本次新版打开，旧版 HTML 程序不支持新增字段。

## 功能补充

- **全局搜索**：标题栏搜索框（Ctrl+F / Ctrl+K）同时搜索所有项目的名称、城市、日期、模块、地点、车次、备注、预约说明和确认号；多个词用空格分隔，需同时匹配。
- **在线汇率**：项目设置 → 预算及汇率 →“在线更新汇率”。先取欧洲央行参考汇率（Frankfurter），其余币种用 ExchangeRate-API 补齐，填入表单后需点保存才生效。
- **版本历史**：更多 → 版本历史。每次保存自动记录，10 分钟内合并为一个版本；自动版本保留 30 天，命名版本一直保留。恢复前会保留当前内容的备份，恢复后可按 Ctrl+Z 撤销。
- **导出日历**：更多 → 导出日历 (.ics)。要求每个模块都有具体时间（交通需每一程都有出发时间），否则会提示“填写时间”并跳转打开第一个未填写的模块。每个模块（含入住、回酒店、退房各自）生成独立事件，只有开始时间时按 1 小时显示；可选每日全天概览和提前提醒；重复导出的事件 UID 不变，导入时会更新而不会重复。
- **预订信息与附件**：模块编辑的“预订与预约”中可填写平台、联系方式、截止日期（保存在 `.trip` 的 `bookingInfo` 中），并添加确认单等附件（单个最大 50 MB）。
- **两种导出**：更多 → 导出 .trip 文件（纯项目文件，供网页版打开）；导出整合包 `.trippack`（项目 + 附件 + 版本历史，通过“打开文件”或拖入窗口导入，已存在的项目会作为副本导入）。

附件和版本历史保存在软件目录的 `data\local\`，只有整合包会带上它们。删除项目时它们一同移入回收站。

## 构建

本机 SDK 由 `global.json` 固定。发布配置会包含 WinUI 界面资源和运行依赖。

```powershell
dotnet restore TripPlanner.sln
dotnet build src/Trip.WinUI/Trip.WinUI.csproj -c Debug
dotnet publish src/Trip.WinUI/Trip.WinUI.csproj -c Release -r win-x64 --self-contained true -o artifacts/release/旅行规划 -p:DebugType=None -p:DebugSymbols=false
```

## 验证

```powershell
dotnet run --project tests/Trip.Tests -c Release -- ..
dotnet run --project tests/Trip.Tests -c Release -- .. --pdf-only
```

测试会生成隔离数据和 PDF，可重新生成。原始资料位于仓库根目录的 `reference/`，互操作测试还依赖 `web/`。实际运行不需要 Node.js；原版 JavaScript 互操作测试使用本机 Node.js。

2026-11-25 目录迁移后，以上完整测试 60 项通过，WinUI Debug 编译通过（0 警告、0 错误）。旧编译与测试缓存已归档至仓库根目录的 `.local/cache/`，不提交 Git。发布程序仍在本目录的 `artifacts/release/`。

上传与目录迁移说明见 [仓库维护说明](../docs/仓库维护说明.md)。当前 iOS 的 v6 合同适配尚未完成，跨端交换状态以 [iOS README](../ios/README.md) 为准。
