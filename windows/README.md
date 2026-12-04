# 旅行规划 · Windows 1.0.1

当前桌面应用采用 .NET 8 / WinUI 3。本目录包含 Windows 源码、测试和工具；以下命令均在仓库的 windows/ 目录中执行。完整解决方案为 `TripPlanner.sln`，Visual Studio 启动项目选择 `Trip.WinUI`。`Trip.App` 保留早期 WPF 前端及共享视图模型，当前交付程序不依赖它的界面。

## 运行

关闭旧窗口，运行 `artifacts/release/旅行规划/TripPlanner.WinUI.exe`。所有数据都保存在软件目录内：`data\`（工作区、版本历史、临时预览）和 `projects\`（新建的项目文件），移动或备份时复制整个运行目录即可，重新发布时不要删除这两个文件夹。旧版保存在用户目录（`%LOCALAPPDATA%\TripPlanner.Native`、`文档\旅行规划`）的数据会在首次启动时自动迁移，旧文件移入回收站；项目使用 `.trip v6.1` 格式（v4、v5、v6 文件可直接打开并自动升级，保存时写为 v6.1）；更旧的格式会明确拒绝打开，更新版本软件创建的文件会提示升级。 多程交通可分别保存费用；包含分程费用的项目应使用本次新版打开，旧版 HTML 程序不支持新增字段。

## 功能补充

- **全局搜索**：标题栏搜索框（Ctrl+F / Ctrl+K）同时搜索所有项目的名称、城市、日期、模块、地点、车次、备注、预订平台和联系方式；多个词用空格分隔，需同时匹配。
- **在线汇率**：项目设置 → 预算及汇率 →“在线更新汇率”。先取欧洲央行参考汇率（Frankfurter），其余币种用 ExchangeRate-API 补齐，填入表单后需点保存才生效。
- **版本历史**：侧栏 → 版本历史 → 选择项目。每次保存自动记录，10 分钟内合并为一个版本；自动版本保留 30 天，命名版本一直保留。恢复前会保留当前内容的备份，恢复后可按 Ctrl+Z 撤销。
- **导出日历**：导出 → 导出日历 (.ics)。要求每个模块都有具体时间（交通需每一程都有出发时间），否则会提示“填写时间”并跳转打开第一个未填写的模块。每个模块（含入住、回酒店、退房各自）生成独立事件，只有开始时间时按 1 小时显示；可选每日全天概览和提前提醒；重复导出的事件 UID 不变，导入时会更新而不会重复。
- **预订信息**：模块编辑的“预订与预约”中可填写平台、联系方式、截止日期（保存在 `.trip` 的 `bookingInfo` 中）。
- **导出**：右上角「导出」可生成 PDF 行程单、`.trip` 项目或 `.ics` 日历。
- **定时外观**：设置 → 外观 → 定时，选好浅色和深色的切换时间后点击「保存时间」。

版本历史保存在软件目录的 `data\local\`，从侧栏「版本历史」选择项目查看。

## 构建

本机 SDK 由 `global.json` 固定。发布配置会包含 WinUI 界面资源和运行依赖。

```powershell
dotnet restore TripPlanner.sln
dotnet build src/Trip.WinUI/Trip.WinUI.csproj -c Debug
dotnet publish src/Trip.WinUI/Trip.WinUI.csproj -c Release -r win-x64 --self-contained true -o artifacts/release/旅行规划 -p:DebugType=None -p:DebugSymbols=false
```

## 安装包

安装包输出为 `artifacts/installer/TripPlanner-1.0.1-win-x64-Setup.exe`，适用于 Windows 10 1809 及以上的 x64 系统。默认安装到 `%LOCALAPPDATA%\Programs\TripPlanner`，当前用户安装无需管理员权限，包含 .NET、Windows App SDK 和 Visual C++ 运行依赖。

安装程序固定使用简体中文，不显示语言选择界面。安装时注册 `.trip` 文件类型及“打开方式”，创建开始菜单快捷方式，可选桌面快捷方式。不注册开机自启、服务或计划任务。如果 Windows 已给 `.trip` 指定其他默认应用，可在文件右键“打开方式”中选择“旅行规划”并设为默认。

安装包不包含本机行程和设置；覆盖安装与卸载均保留软件目录中的 `data/` 和 `projects/`。从旧的便携版转移时，请先退出程序，再将这两个目录复制到新安装目录；外部项目文件继续保留在原位置。

重新打包需要 Inno Setup 6 与 Visual Studio 的 x64 Visual C++ 可再发行 CRT 目录：

```powershell
./tools/build-installer.ps1
# 也可显式指定 -InnoCompiler 和 -VcRuntimeDirectory
```

脚本每次创建新的隔离发布目录，检查没有个人数据后再打包。安装脚本在 `installer/TripPlanner.iss`；简体中文翻译文件来自 [Kira 的 Inno Setup 翻译](https://github.com/kira-96/Inno-Setup-Chinese-Simplified-Translation)。

## 测试

本机界面和性能验收优先使用仓库根目录 `测试用.trip文件/` 中的 `JP行程单.trip` 与 `天津.trip`。复制到隔离工作区后再运行，保留原文件。这两份行程只用于本机验证，不提交 Git。

```powershell
dotnet run --project tests/Trip.Tests -c Release -- ..
dotnet run --project tests/Trip.Tests -c Release -- .. --pdf-only
```

测试会生成隔离数据和 PDF，可重新生成。原始资料位于仓库根目录的 `reference/`，互操作测试还依赖 `web/`。实际运行不需要 Node.js；原版 JavaScript 互操作测试使用本机 Node.js。

上传与目录迁移说明见 [仓库维护说明](../docs/仓库维护说明.md)。跨端交换和原生验证状态以 [iOS README](../ios/README.md) 为准。
