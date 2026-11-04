# 旅行规划 1.0.0

当前桌面应用采用 .NET 8 / WinUI 3。完整解决方案为 `TripPlanner.sln`，Visual Studio 启动项目选择 `Trip.WinUI`。`Trip.App` 保留早期 WPF 前端及共享视图模型，当前交付程序不依赖它的界面。

## 运行

关闭旧窗口，运行 `artifacts/release/旅行规划/TripPlanner.WinUI.exe`。移动应用时复制整个运行目录。用户工作区保存在 Windows 用户数据目录，项目使用 `.trip v4` 格式；旧格式会明确拒绝打开，更新版本软件创建的文件会提示升级。 多程交通可分别保存费用；包含分程费用的项目应使用本次新版打开，旧版 HTML 程序不支持新增字段。

## 构建

本机 SDK 由 `global.json` 固定。发布配置会包含 WinUI 界面资源和运行依赖。

```powershell
dotnet restore TripPlanner.sln
dotnet build src/Trip.WinUI/Trip.WinUI.csproj -c Debug
dotnet publish src/Trip.WinUI/Trip.WinUI.csproj -c Release -r win-x64 --self-contained true -o artifacts/release/旅行规划 -p:DebugType=None -p:DebugSymbols=false
```

## 验证

```powershell
dotnet run --project tests/Trip.Tests -c Release -- .
dotnet run --project tests/Trip.Tests -c Release -- . --pdf-only
```

测试会生成隔离数据和 PDF，可重新生成。原始资料位于 `reference`。实际运行不需要 Node.js；原版 JavaScript 互操作测试使用本机 Node.js。
