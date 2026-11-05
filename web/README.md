# 旅行规划 · 网页版

纯静态单页，无需构建和服务器：直接打开 `index.html` 即可使用，也可以把 `web/` 目录部署到任意静态托管。

- **数据**：保存在当前浏览器的 IndexedDB 中，只在这台设备、这个浏览器里可见。清除站点数据会删除项目，请定期导出 `.trip` 备份。
- **与 Windows 版交换**：导入/导出 `.trip` v5 文件（v4 文件导入时自动升级）。校验规则与 `Trip.Core/Contract.cs` 一致，网页版导出的文件可由 Windows 版直接打开。
- **功能**：项目管理、六类行程模块、住宿地点记忆、交通分程与分程费用、预订信息（平台、确认号、联系方式、链接、截止日期）、预订总览、预算图表与汇率、导出日历 `.ics`（规则同 Windows 版：每个模块都要有具体时间）、撤销/重做、浅色/深色外观。
- **未移植**：全局搜索、在线汇率、版本历史、PDF 导出、文件夹分组与拖拽排序、`.trippack` 整合包、预订附件。

## 文件

| 文件 | 内容 |
| --- | --- |
| `js/model.js` | `.trip` 契约校验与行程计算（移植自 `Trip.Core`），可在 Node 中 `require` |
| `js/calendar.js` | iCalendar 导出（移植自 `Calendar.cs`） |
| `js/store.js` | IndexedDB 存储与界面偏好 |
| `js/app.js` | 界面 |

本地预览：`python -m http.server 8765 --directory web`，然后访问 http://localhost:8765 。
