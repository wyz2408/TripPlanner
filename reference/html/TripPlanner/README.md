# 旅行规划 0.8.2 · Windows

与 Web 0.8.2 使用相同的 `.trip` v4 数据结构和动画。支持六类行程模块、住宿地点记忆、交通分程、预算图表、自定义币种、文件夹分组、多项目管理及 PDF 导出。已移除账本、实际消费、备选模块和历史版本备份。

项目封装为 `{format:"trip-planner",version:4,project:{...}}`。旧结构直接提示不支持，不迁移。workspace-v2.json 单独保存文件夹、路径和界面状态，不混入项目文件。保存采用临时文件写入后原子替换，检测外部修改；删除项目使用系统回收站。既有历史备份不会被主动删除。

`npm ci` 安装依赖，`npm start` 启动，`npm run dist:win` 生成 Windows x64 安装程序。
`node --test model.test.cjs editor.test.cjs budget.test.cjs desktop/model.test.cjs` 检查模型、编辑、图表、存储和 PDF 文档生成。

Windows 使用连接侧栏的自定义标题区和系统窗口按钮。Windows 11 支持 Mica 背景，其他系统使用统一底色。实际效果随系统设置而变化。

Windows 原生窗口、安装、文件关联和 PDF 最终排版需实机验证。项目通过 `.trip` 文件交换，不提供云端自动同步。
