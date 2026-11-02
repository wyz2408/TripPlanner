# 旅行规划 Windows 原生版重写交接说明

本文可直接交给 Codex 作为实现依据。基准是现有 **1.0.0** Web/Windows 程序的实际行为；`.trip` 文件格式为 **v4**，应用版本号与文件格式版本号是两回事。目标是用 **C# + Windows 原生 UI** 重写 Windows 客户端，并继续与现有 Web 版交换同一份文件。现有 `TripPlanner/` 是 Electron 参考实现，`web081/` 是 Web 参考实现；若这些源码可交给 Codex，以 `model.js` 的读写与校验为准。

## 1. 产品与交付范围

- 离线、个人使用；以电脑阅读和 A4 打印为主。桌面程序为真正的 Windows 原生界面，建议按用户现有文件管理项目的技术选型和视觉体系使用 WinUI 3/C#，不要把整个 Web 页面装进 WebView2 当作主界面。
- 左侧是可收起的项目侧栏，含多个行程和本地文件夹；右侧为项目编辑区。文件夹、当前项目、侧栏展开状态属于**本机工作区状态**，不属于 `.trip`；可将工作区索引放在应用数据目录。文件夹只是逻辑分组，不要求移动磁盘上的项目文件。
- 项目有“每日行程”、可关闭的“预算”、以及“预订”三个视图。顶部项目名称、保存状态、项目设置、保存/另存为、PDF 导出保持可见。项目编辑有撤销/重做（当前实现最多 40 步，运行期状态），日期切换、拖动与上移/下移排序、复制/剪切/粘贴/转换/跨天移动/删除模块。
- 六种模块：`activity` 景点与活动、`transport` 交通、`stay` 住宿、`meal` 餐饮、`note` 自由备注、`checklist` 事项清单。交通视觉上是较窄的连接模块，按每程展示路线、方式、班次、时间；其他模块按类型显示不同的克制底色和清晰的文字类别。模块细节直接可读，金额、预约说明、备注分开标注。
- 行程日只保存日期、当天城市、备注和有序模块。Day 编号由首日日期与 `settings.dayStart` 计算，允许日期有间隔；没有 Day 主题、当晚住宿字段。
- 项目设置依次是基本信息、同行人员、规划选项、预算及汇率。规划选项包括多货币、多时区、多人、启用预算。关闭预算**仅隐藏预算视图**，模块金额仍可填写、保存和导出。多货币/时区/多人主要用于简化表单，已有数据不能因关闭选项而被删除。
- 住宿行动仅 `入住` / `退房` / `回酒店`；只有入住才有预订、预约说明与金额。输入住宿地点时提示本项目已用地点，记忆列表存于 `settings.stayPlaces`，但可从先前住宿模块推断。
- 预订状态为未设置、无需预订、待预订、已预订；预订视图列出后两者，支持筛选及编辑。清单模块无预订字段，支持逐项勾选。
- 预算只汇总模块中的**计划费用**；无账本、实际消费、AA、历史版本备份。展示各币种原值、人民币合计、预算剩余、分类占比图、按日费用柱形图与明细；图表交互低干扰，所有日期应在同一图内适配。缺少某种非人民币币种汇率时，人民币合计/图表显示待填写，不能以零代替。
- PDF 导出四种文档：详细行程、行程总览、预算摘要、预订摘要；可选当前日/全程、是否显示金额、是否显示备注、详细行程是否每天另起页。详细行程 A4 纵向，另外三种 A4 横向；需要中文嵌字/可靠字体回退、分页、页码、适合打印的留白和正确的主题色。Web 版只负责打开/修改/下载 `.trip`，不要求 Web 导出 PDF。

## 2. `.trip` 文件契约

文件是 **UTF-8 JSON 文本**，扩展名 `.trip`，不是 ZIP 或数据库。顶层必须恰好包含：

```json
{"format":"trip-planner","version":4,"project":{}}
```

上面的空 `project` 只是展示封装，**不能作为有效文件**；完整有效文件见随附 `杭州三日示例.trip`。读入时可接受 UTF-8 BOM，写出时建议无 BOM、缩进 2 空格。当前两端模型会拒绝缺字段、额外字段或错误类型；C# 实现不可把未知字段悄悄丢掉再保存，否则可能破坏跨端数据。

### 2.1 项目与设置

| JSON 路径 | 类型和意义 |
| --- | --- |
| `project.id` | 非空字符串，项目标识；建议 UUID。复制项目时新建。 |
| `project.name` | 非空，最多 200 字符。 |
| `project.description` | 简介，最多 500 字符，可空。 |
| `project.notes` | 项目备注，最多 20000 字符，可空。 |
| `project.settings.dayStart` | `0` 或 `1`，Day 起始编号。 |
| `project.settings.timeZone` | 默认 IANA 时区，见下方白名单。 |
| `project.settings.participants` | 1–100 人；每人 `{id,name}`，`name` 非空、最多 200 字符。即使 `multiPeople=false` 也保留数组。 |
| `project.settings.stayPlaces` | 去重的住宿地点字符串数组，至多 500 个。 |
| `project.settings.features` | 必须恰有四个布尔值：`multiCurrency`,`multiTimezone`,`multiPeople`,`budget`。 |
| `project.settings.money.currency` | 默认币种代码，须为内置或本项目自定义币种。 |
| `project.settings.money.customCurrencies` | 代码到名称的对象；最多 50 种，代码为 3–8 位大写英文字母，不能与内置代码重名。 |
| `project.settings.money.rates` | 币种代码到人民币汇率的对象，表示 **1 单位该币种 = 数值 CNY**；不允许 `CNY` 键；只允许已定义币种，值为大于 0 且不超过 1e9 的有限数。无需为未使用币种填写。 |
| `project.settings.money.budget` | 人民币预算上限，`null` 或 0–999999999 的有限数。不是模块金额的开关。 |
| `project.days` | 按日期升序的行程日数组；最多 500 天。 |

内置币种：`CNY`、`JPY`、`GBP`、`USD`、`EUR`、`HKD`、`NZD`。当前支持的 IANA 时区白名单：`Asia/Shanghai`、`Asia/Tokyo`、`Europe/London`、`Europe/Paris`、`Asia/Singapore`、`America/New_York`、`America/Los_Angeles`、`Pacific/Auckland`、`UTC`。如需扩充，必须先协调 Web 端校验器；C# 版单独添加会导致文件无法在 Web 打开。

### 2.2 行程日与模块共性

每个行程日恰有 `{id,date,city,notes,items}`：`date` 为有效公历 `YYYY-MM-DD` 且项目内唯一；`city` 非空、最多 200 字符；`notes` 最多 20000 字符；`items` 为**有序**数组，每日最多 1000 项。全项目的项目、参与者、行程日和模块 ID 不能重复。模块基础字段是 `{id,type,notes}`，`notes` 最多 20000 字符；其余字段按类型严格区分。

| 模块 `type` | 除基础字段外**必须**具有的字段 | 不应出现的字段 |
| --- | --- | --- |
| `activity` / `meal` / `note` | `name,location,schedule,booking,reservation,cost` | `legs,place,action,checks` |
| `checklist` | `name,location,schedule,checks,cost` | `booking,reservation,legs,place,action` |
| `stay`，入住 | `place,action,schedule,booking,reservation,cost` | `name,location,legs,checks` |
| `stay`，退房或回酒店 | `place,action,schedule` | `booking,reservation,cost,name,location,legs,checks` |
| `transport` | `legs,booking,reservation,cost` | `schedule,name,location,place,action,checks` |

`name`、`place` 非空且最多 200 字符；`location` 最多 500 字符；`reservation` 最多 1000 字符。`booking` 是 `unknown` / `none` / `pending` / `booked`。`checks` 最多 1000 项，每项**恰好** `{text,done}`，非空文字最多 200 字符，`done` 为布尔。请注意 `checklist` 仍有 `cost` 字段，但没有 `booking` 和 `reservation`。

非交通模块 `schedule` 三选一，分别是：

```json
{"mode":"none"}
{"mode":"period","label":"上午"}
{"mode":"time","start":"09:00","end":"11:00","endDayOffset":0}
```

`period.label` 非空、最多 200 字符；`time` 模式中的 `start` / `end` 是 `HH:mm` 或空字符串，`endDayOffset` 必须是 `0`/`1`/`2`（当天、次日、第 3 天）。当天且两个时刻都有值时，结束不得早于开始。不同模式只写自身字段，不能同时写时间段和具体时间。默认 `none`，时间线未安排时留白。

`cost` 是 `null` 或以下二者之一；存储的是**单价**，预算汇总时按人数计算：

```json
{"amount":45.5,"currency":"CNY","basis":"total"}
{"amount":45.5,"currency":"CNY","basis":"person","count":2}
```

`amount` 为 0–999999999 的有限数字；`count` 为 1–100 的整数。`basis=total` 时绝不能写 `count`。新建模块默认表单为“每人”且计价人数默认为项目人数；这只是界面默认值，不要在缺少 `cost` 时写入金额。预算折算公式：`计划金额 = amount × (basis == person ? count : 1)`；分币种求和时四舍五入到分；`CNY总额 = CNY金额 + Σ(其他币种金额 × 对应 rates)`，最终保留两位。此汇率为项目手填，并非联网实时汇率。

### 2.3 交通及换乘

`transport.legs` 是有序的 1–30 程数组。每程**恰好**为 `{mode,service,from,to,seat,timing,departure,arrival}`。`from`/`to` 非空，最多 200 字符；`service`/`seat` 最多 300 字符。交通方式仅 `飞机`、`铁路`、`地铁`、`公交`、`步行`、`驾车`、`出租车`、`轮船`、`其他`。

`service` 的表单标题随方式变化：飞机为“航班号 / 机型”，铁路/轮船为“班次”，公交/地铁为“线路”，其他为“线路 / 航班 / 车次”；步行/出租车/驾车禁填，文件里必须为 `""`。`seat` 为“舱位 / 车厢 / 座位”。不要引入“交通安排”大文本框或“时段说明”。路线直接由各程的 `from → to` 组成。

交通 `timing` 四选一：`{"mode":"none"}`、`{"mode":"time"}`、`{"mode":"duration","minutes":90}`、`{"mode":"period","label":"下午"}`。时长是 1–10080 分钟的整数；时间段名称非空且最多 200 字符。每程的 `departure` 和 `arrival` 始终存在，且**恰好** `{dayId,time,zone}`：`dayId` 指向本项目行程日；`time` 是空字符串或 `HH:mm`；`zone` 使用上方 IANA 白名单。只有 `timing.mode=time` 时可写非空 `time`；其他模式的两个时间必须为 `""`。显示时，具体时间可推算时长；仅“时长”模式时间线留白、模块内显示时长。交通模块本身不显示时区变化的单独标记。

第一程出发 `dayId` 必须等于包含该交通模块的行程日 `id`；每程到达日期不能早于出发日期；已填写的出发和到达时刻须按各自日期和时区转为 UTC 检查，到达不得早于出发，下一程出发不得早于上一程到达。跨天日期通过所引用的行程日表达，不能仅根据时刻字符串猜测。编辑首程日期或跨天移动时，须保持这些关联有效，缺少目标日期则拒绝移动并提示。

### 2.4 文件打开、保存及错误

- 打开时检查 `.trip` 扩展名、最大 10 MiB、JSON、顶层标识和 v4，再逐级严格校验；结构无效不可进入编辑，也不能以“纠正格式”的名义覆盖原文件。
- 当 `format` 是 `trip-planner` 且 `version` 缺失或小于 4 时，明确提示：**“该文件版本过旧，当前版本不支持打开。”** 无迁移器。其他格式或版本提示“不支持此项目文件格式或版本。”，损坏 JSON 提示“文件内容损坏，无法读取。”。
- 桌面端修改后约 300 ms 合并自动保存；显式保存要等队列写完。先验证，再写同目录临时文件并原子替换；检测打开后磁盘文件被外部修改，不可静默覆盖，应给出重新打开或另存的选项。失败要留在未保存状态。Web 端没有后台写盘，新建/修改后通过“下载项目文件”保存，并在离开未保存项目时提示。
- 同一个 `.trip` 的 ID 不应因再次打开、另存为或正常保存而变化。复制项目须重新生成项目、参与者、日期、模块 ID，并重定向交通 `dayId`。本地工作区可提供新建/重命名/删除文件夹、展开/收起、项目右键打开/复制/另存为/移动/删除；删除项目文件送系统回收站，删除文件夹仅取消分组。
- `.trip` **不保存**窗口宽度、侧栏、文件路径、文件夹、当前 Day、选中项、临时表单、撤销历史、PDF 设置、动画状态等 UI 信息。

## 3. C# 实现建议及验收

建议划分 `Trip.Contracts`（明确 JSON 属性名的 DTO、v4 校验、预算计算）、`Trip.Storage`（项目文件和本机工作区、原子保存/冲突检测）、`Trip.App`（WinUI 3 视图、命令、编辑状态/撤销栈）和 `Trip.Pdf`（独立的 A4 排版导出）。使用显式 JSON 属性名、UTF-8 与跨平台稳定的数值和时间类型；在反序列化后先做严格校验，再呈现 UI。`settings.features` 是表单显示规则而非删除数据的依据。用本地状态维护选中行程日、选中模块、编辑中草稿、筛选器；保存时只序列化项目 DTO。

把 `杭州三日示例.trip` 当作跨端合同测试：

1. Web 能打开随附文件；原生版打开后显示三天、城市、交通换乘、住宿、清单、金额和预订。
2. 原生版新增模块、更改时间、币种及预算后保存、退出、重启，原生版和现有 Web 版均能完整打开；Web 编辑后下载的文件也能在原生版打开。保存前后 ID、日期关联和未知但合法的已有值都保留。
3. `features.budget=false` 时预算页消失，但金额可编辑并往返保存；住宿改成退房时移除 `booking`、`reservation`、`cost` 三个字段；切换合计计价时移除 `count`。
4. 旧 `version=3` 提示上述固定旧版消息；版本号高于 4、缺字段、额外字段、错误时区、重复日期、无效交通关联应拒绝而不能崩溃或覆盖文件。
5. 模块排序、跨天移动、换乘顺序、撤销/重做、侧栏收起与窗口缩放均正常；自动保存失败和外部编辑冲突可恢复；PDF 四种模式的中文、分页、颜色与页码在真实 Windows 打印环境中检查。

**给 Codex 的直接任务**：以现有 Web 1.0.0 的 `.trip` v4 为唯一交换契约，使用 C# 和 Windows 原生 UI 完整重写 Windows 版；先完成严格读写、验证和跨端往返测试，再实现多项目/文件夹、行程编辑、预算、预订及 PDF。请保留 `.trip` v4 字段和行为，不迁移旧版、不引入已移除的账本/实际消费/备选/预订事项或自定义模块。参考此文和示例文件；如可访问现有源码，优先核对 `TripPlanner/model.js`、`app.js`、`budget.js`、`print.js`、`desktop/store.cjs` 与 `web081/model.js`。最终交付可构建工程、安装/运行说明和覆盖跨端文件往返的测试结果。
