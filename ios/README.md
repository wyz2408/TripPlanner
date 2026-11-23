# 旅行规划 · iPhone

在 Mac 上打开 `TripPlanner.xcodeproj`，选择 **TripPlanner** 方案和 iOS 26 或更高版本的 iPhone 模拟器，按 **⌘R** 运行。请保留完整仓库的目录结构，工程引用了上一级目录中的 `web/js/model.js`。首次构建需要还原 ZIPFoundation 0.9.19，应用使用时可离线。

在 iPhone 上从「文件」打开 Windows 导出的 `.trippack`，或在行程列表点击导入。时间线用于查阅，点模块可调整金额、勾选事项和添加票据。点「编辑行程」管理行程日和模块。右上角菜单可查看预算、预订、预览 PDF 或分享整合包。

再次导入同一项目会预览改动。两端各自改了不同字段时可以合并。遇到冲突，可保留导入文件为副本，或采用文件版本并把手机原稿另存。现有 Windows 程序收到同一项目 ID 的整合包时会建立副本。

**验证**　在 Xcode 中按 **⌘U** 运行交换、冲突保护和 PDF 测试。测试资源 `WindowsExchange.trippack` 由 Windows 版导出器从仓库随附的杭州示例生成，只随测试目标打包。在 Windows 的仓库根目录可运行 `node --test ios/TripPlannerTests/contract.test.cjs` 单独检查共享数据规则。

**真机与发布**　在 Xcode 的 Signing & Capabilities 中选择自己的 Team 和可用的 Bundle Identifier。工程尚待模拟器和真机验收，签名与商店提交需要在具备相应凭据的 Mac 构建环境完成。

