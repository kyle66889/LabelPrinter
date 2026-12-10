# LabelPrinter

标签打印客户端 —— Windows 系统托盘程序。

让网页系统把标签打到本机打印机：兼容 MZL（C-Lodop 接口）和 魔方（菜鸟打印组件接口），也提供本地 REST 接口，通过 RAW 方式发送到标签机（Zebra / Eltron 等）或 LPT 并口。支持三种固定标签尺寸（4×2 / 4×3 / 4×6），每种尺寸可独立绑定打印机、REST 端口与打印类型。

## 界面预览

<img width="1540" height="864" alt="image" src="https://github.com/user-attachments/assets/148ff6b1-7e24-4b89-8c46-9a1e5f10bdd2" />

设置界面：顶部显示本机局域网 IP，每行一种尺寸，含默认标记、调用链接（`http://ip:端口/LabelPrint`）、打印机、类型、端口、启用开关与独立测试按钮。



注意对于mzl兼容模式，第一次需要添加ssl证书，如图点击“yes” 加入证书
<img width="761" height="820" alt="image" src="https://github.com/user-attachments/assets/4897b6bc-c3e4-466a-8e67-1dfba0540d29" />



## 下载

不需要自己编译：在 [Releases 页面](https://github.com/FBD-Groups/LabelPrinter/releases/latest) 下载最新的 `LabelPrinter-win-x64.zip`，解压后直接运行 `LabelPrinter.exe` 即可——自包含发布，已内置 .NET 8 运行时，目标机器无需额外安装任何东西。

当前推荐版本：**[v1.3.0](https://github.com/FBD-Groups/LabelPrinter/releases/tag/v1.3.0)**（魔方配货单/出库单/条码纸等结构化模板、A4 单据单独分流到 A4 打印机、防重复打印更稳）。上一版本为 [v1.2.0](https://github.com/FBD-Groups/LabelPrinter/releases/tag/v1.2.0)（新增魔方打印兼容，替代菜鸟打印组件）。

## 环境要求

从源码构建（非必须，仅当你要修改代码时）：

- Windows 10 / 11
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

## 功能

| 功能 | 说明 |
|------|------|
| 多尺寸支持 | 固定三种尺寸 4×2 / 4×3 / 4×6，每种独立配置打印机、REST 端口、打印类型（EPL/ZPL/文本/PDF）与启用开关；其中一种可标记为默认（仅用于设置界面高亮，不影响路由） |
| REST 本地接口 | 每个启用的尺寸各自监听一个端口，`POST /LabelPrint`，供本机脚本或其他程序调用 |
| 系统托盘 | 后台常驻，托盘提示显示 魔方 服务状态（监听中 / 端口被占 / 未启用）；魔方 打印失败时弹出气泡提示 |
| 设置界面 | 逐尺寸选择打印机 / 类型 / 端口 / 启用状态，显示本机局域网 IP，支持逐尺寸测试打印 |
| MZL Lodop 兼容 | 模拟 C-Lodop 本机服务，MZL「打印运单」无需改网页；支持 http（8000/18000）与 https（8443/8444） |
| 魔方 兼容（v1.2.0） | 在 `ws://localhost:13528` 模拟菜鸟打印组件，魔方「一票一件」等页面无需改网页；替代菜鸟组件，见下文「魔方 兼容」 |
| MZL 兼容性自检（v1.1.6） | 设置窗口右上角 ⚙：只读检查 MZL 打不出的各个卡点（端口、旧 C-Lodop、打印机、域名、代理、证书、浏览器放行、请求是否到达），逐项给出解决方案，见下文「MZL 兼容性自检」 |
| 一键放行浏览器（v1.1.6） | 自检发现 Chrome/Edge 没放行 MZL 访问本机时，弹出管理员确认，把 MZL 网站加入浏览器的放行名单 |
| 接管旧版（v1.1.6） | 重复启动时不再只提示「已在运行」，而是询问是否关闭正在运行的旧版并继续启动（仅限本程序的进程） |
| 打印队列 | Lodop / 魔方 任务先入队再回复成功，后台串行打印；崩溃/重启可从磁盘续打，避免连扫翻页丢单 |
| 开机自启 | 写入当前用户注册表 `Run` 项 |
| 日志 | 运行日志（成功/失败）写入 `logs/labelprinter-<日期>.log`；设置页可回看当天日志；失败另有可重打清单 |

## 架构

```
本机脚本 (REST)     MZL 浏览器 (C-Lodop API)     魔方 浏览器 (菜鸟组件协议)
   │ :48210–48212        │ localhost:8000 / :8443     │ ws://localhost:13528
   ▼                     ▼                            ▼
┌──────────────────────────────────────────────────────────────┐
│  LabelPrinter（系统托盘）                                       │
│   REST  │  Lodop 兼容 + 打印队列  │  魔方 兼容 + 打印队列        │
└───────────────────────┬──────────────────────────────────────┘
                        │ RAW / LPT / GDI(PDF)
                        ▼
               标签机 / Windows 打印机
```

## 快速开始

### 构建

```powershell
dotnet build -c Release
```

输出：`bin\Release\net8.0-windows10.0.19041.0\LabelPrinter.exe`

### 运行

1. 运行 `LabelPrinter.exe`（单实例；已有一份在运行时，会询问是否关闭旧版并继续启动，选「否」则新开的这份直接退出）
2. 在系统托盘（任务栏右下角 **^**）找到图标
3. 双击图标或右键 **设置…** 打开配置窗口
4. 设置窗口顶部显示本机局域网 IP，供其他机器配置 REST 调用地址参考
5. 在顶部 **魔方兼容** 行勾选启用、选择打印机；为每种尺寸（4×2 / 4×3 / 4×6）选择打印机、打印类型、端口、是否启用，点击 **保存**

每一行尺寸都有独立的 **测试** 按钮，发送与当前打印类型（EPL/ZPL/文本/PDF）匹配的样张，验证打印机是否正常。

## 配置

配置文件位于 exe 同目录的 `appsettings.json`，也可在设置界面修改后自动保存。

```json
{
  "LabelPrinter": {
    "AllowLanAccess": false,
    "RunAtStartup": false,
    "LabelFormats": [
      { "Size": "4x2", "Alias": "4x2", "PrinterName": "", "PrintType": "Epl", "Port": 48210, "Enabled": true, "IsDefault": false },
      { "Size": "4x3", "Alias": "4x3", "PrinterName": "", "PrintType": "Epl", "Port": 48211, "Enabled": true, "IsDefault": false },
      { "Size": "4x6", "Alias": "4x6", "PrinterName": "", "PrintType": "Epl", "Port": 48212, "Enabled": true, "IsDefault": true }
    ],
    "LodopCompat": {
      "Enabled": false,
      "PrinterName": ""
    },
    "CainiaoCompat": {
      "Enabled": true,
      "PrinterName": "",
      "PrintPreviews": true,
      "AllowedOrigins": []
    }
  }
}
```

> 以上是字段全貌（各字段含义见下表）。**v1.1.3 起，全新安装（尚无 `appsettings.json`）生成的实际默认值并非如此**，见下方「首次安装默认值」。已存在的 `appsettings.json`（升级场景）不受影响，原有值照常保留。

### 首次安装默认值（v1.1.3+）

仅当 exe 同目录**没有** `appsettings.json`（全新安装/全新目录）时生效，升级覆盖已有安装不会改动现有配置：

| 配置项 | 首次安装默认值 |
|--------|----------------|
| `RunAtStartup` | `true`（开机自启） |
| `LabelFormats`（4x2/4x3/4x6） | 全部 `Enabled: false`，保留在界面里但不监听端口，按需自行开启 |
| `LodopCompat.Enabled` | `true`（MZL 兼容默认启用） |
| `LodopCompat.PrinterName` | 自动挑选：已安装打印机里名称包含 `bixolon`（不区分大小写）的优先；没有则选系统安装列表里的第一台；都没有则留空，需在设置界面手动选 |
| `CainiaoCompat.Enabled` / `PrinterName` | 启用；**但本机装有菜鸟打印组件时不启用**（13528 留给它，不影响其他平台打菜鸟面单）。打印机与 `LodopCompat.PrinterName` 相同 |

也就是说全新安装开箱即用的路径是「MZL 打印运单」，4x2/4x3/4x6 这几个固定尺寸端口默认关闭，需要用的话自己在设置里勾选启用。

| 配置项 | 说明 | 默认值 |
|--------|------|--------|
| `AllowLanAccess` | REST 监听地址：`true` 绑定 `http://+:<port>/`（局域网内其他机器可访问，需以管理员身份运行或提前执行 `netsh http add urlacl`）；`false` 仅绑定 `http://localhost:<port>/` | `false` |
| `RunAtStartup` | 是否开机自启 | 首次安装 `true`；升级保留原值 |
| `LabelFormats` | 标签尺寸列表，固定三项（4x2 / 4x3 / 4x6），见下表 | — |
| `LodopCompat` | MZL C-Lodop 兼容：`Enabled` / `PrinterName`（建议选能打 PDF 的 Windows 打印机） | 首次安装启用+自动选打印机（见上）；升级保留原值 |
| `CainiaoCompat` | 魔方 兼容（`ws://localhost:13528`）：`Enabled` / `PrinterName` / `PrintPreviews`（预览命令直接打印，默认 `true`）/ `AllowedOrigins`（除 `*.fbdshipping.com` 和本机外，额外允许打印的网页主机，如 `"10.0.0.5"`、`"*.example.com"`；默认空，一般不用填）。魔方 命令里指定的打印机本机装了就用它，否则用这里选的 | 配置里没写 `Enabled` 时（全新安装、或从旧版升级）由程序判断一次并保存：本机**没有**菜鸟打印组件 → 启用；**有** → 不启用，启动日志说明原因。之后以设置里的勾选为准。`PrinterName` 为空时自动取 `LodopCompat.PrinterName` |

> v1.2.0 起，旧配置里如果启用了 RMA WebSocket（`EnableWebSocket: true`），启动时会在运行日志写一条 WARNING，提示 RMA 已移除。

> v1.2.0 起移除了 RMA WebSocket 客户端，旧配置里的 `LabelPrinterUrl` / `EnableWebSocket` / `ReconnectDelaySeconds` / `WebSocketConnectTimeoutSeconds` 会被忽略，下次保存时删除。

`LabelFormats` 每一项的字段：

| 字段 | 说明 | 默认值 |
|------|------|--------|
| `Size` | 标签尺寸标识，固定为 `4x2` / `4x3` / `4x6` | — |
| `Alias` | 旧版 RMA WebSocket 的路由别名，v1.2.0 起不再使用，保留只为兼容旧配置 | 同 `Size` |
| `PrinterName` | 目标打印机：Windows 打印机名称，或并口 `LPT1` / `LPT2` / `LPT3` | 空 |
| `PrintType` | 打印类型：`Epl` / `Zpl` / `Text` / `Pdf` | `Epl` |
| `Port` | 该尺寸独立的 REST 监听端口 | `4x2`=48210，`4x3`=48211，`4x6`=48212 |
| `Enabled` | 是否启用该尺寸（禁用则不监听 REST） | 首次安装 `false`；升级保留原值 |
| `IsDefault` | 是否为默认尺寸（仅设置界面单选高亮，不影响打印路由） | 仅 `4x6` 为 `true` |

## 消息格式

### REST

**端点：** `POST http://<host>:<port>/LabelPrint`，其中 `<port>` 决定了打印目标尺寸/打印机（默认 4x2=`48210`，4x3=`48211`，4x6=`48212`，以设置界面或 `appsettings.json` 中的实际值为准）。`<host>` 为 `localhost`（默认）或本机 IP / `+`（开启 `AllowLanAccess` 后）。

**方式一：纯文本**

```
Content-Type: text/plain

N
A20,20,0,4,1,1,N,"Test"
P1
```

**方式二：JSON**

```json
{
  "epl": "N\nA20,20,0,4,1,1,N,\"Test\"\nP1\n"
}
```

请求体中若包含 `alias` 字段会被忽略——REST 请求已经通过监听端口选定了尺寸和打印机，不再需要别名路由。

**响应：** `200 OK` / `400` / `500`，正文为纯文本。

> 打印类型（EPL/ZPL/文本/PDF）是每个尺寸的独立配置，同时决定测试样张的内容和发送方式：
> - **EPL / ZPL**：以 **RAW** 方式把指令字节原样透传给打印机（只有真实标签机 Zebra/Eltron 等能解析），多个标签用空行分隔会拆成多个任务。
> - **文本**：通过打印机的 GDI 驱动渲染成页面（`PrintDocument`），因此在任意 Windows 打印机（Microsoft Print to PDF、激光打印机、标签机）上都能正常打印，而不仅限于标签机；换页符 `\f` 分页。（LPT 并口无驱动，仍按原始字节写入。）
> - **PDF**：请求体须是 PDF 文件字节的 **Base64** 文本。程序用 Windows 自带的 PDF 渲染把每一页画成位图，再走打印机的 GDI 驱动输出（与 Edge 里点打印同一路径），因此普通标签机也能打出 PDF 样张。不支持直接打到 LPT 并口。仓库自带 [`samples/sample-label.pdf`](samples/sample-label.pdf) 可用于测试。
>
> 测试按钮与通过 REST 收到的真实任务，都按对应尺寸的打印类型走上述规则。

### 注意事项：设置类型必须与调用方一致

本机设置里每一行的 **类型**，必须和调用方发来的内容语言一致；程序**不会**根据类型去改写或转换请求体。

| 要点 | 说明 |
|------|------|
| 原样转发 | JSON 字段名 `epl` 只是历史命名，取出的字符串原样发送；不会因为端口设成 ZPL 就把 EPL 转成 ZPL。 |
| EPL ↔ ZPL | 两者发送路径相同（都是 RAW）。端口设为 ZPL 却发送 EPL（或反过来）时，接口仍可能返回 `200 OK`、日志显示成功，但打印机不识别指令，**纸上无输出**。 |
| 文本 / PDF | 发送路径不同（走渲染）。调用方须按该端口类型提交对应格式（纯文本，或 PDF 的 Base64）。 |
| 测试按钮 | 按**该行当前选中的类型**生成样张并发送，与真实 REST 任务同一套规则。测试能出纸，说明该类型与打印机匹配。 |

配置前请确认：该端口绑定的打印机实际工作模式（如驱动名带 `BPL-Z` 多为 ZPL）→ 设置里选同一类型 → 调用方发同一语言的指令。

## MZL / C-Lodop 兼容

MZL「打印运单」走浏览器里的 C-Lodop 脚本。启用设置里的 **MZL 兼容** 行后，本程序会在本机提供与 C-Lodop 相同的入口，网页**不用改**即可把 PDF 打到所选打印机。

| 站点协议 | 本机入口 |
|----------|----------|
| http（如 test.shipswithus.com） | `http://localhost:8000` / `:18000` |
| https（如 fbd.shipswithus.com） | `https://localhost.lodop.net:8443` / `:8444` |

**连扫不丢单：** 收到打印请求后立即入队并返回 `Queued`，后台串行下载 PDF 再打印；队列持久化到 `logs/lodop-print-queue.json`，异常退出后重启可续打。

**日志与失败补打：**

| 位置 | 说明 |
|------|------|
| 设置 → 运行日志 | 当天成功/失败主日志（来自 `logs/labelprinter-<日期>.log`） |
| 设置 → 失败日志 | 未处理失败清单：筛选、全选、打印选中项、清除选中项 |
| `logs/lodop-failures-*.txt` | 日审计（只追加）；超过 30 天的 txt 会自动清理 |
| `logs/lodop-print-failures.json` | 未处理失败池（跨天保留，直到清除或重打入队） |

**使用注意：**

- 浏览器与 LabelPrinter 须在**同一台电脑、同一个 Windows 用户**下运行（证书只信任给当前用户）；请卸载本机真实 C-Lodop，避免抢端口（自检会检测）
- 生产环境请选**真实标签机**（如 BIXOLON），首次安装的自动选择也优先匹配 bixolon 设备；`Microsoft Print to PDF` / `OneNote` 等虚拟打印机仅适合联调测试，不要用于正式打印
- https 站点首次会安装自签证书；若脚本加载失败，**重启浏览器**后再试
- 新版 Chrome（约 142 起）会拦截公网网页访问本机：在 MZL 页面点地址栏左边的图标，把「本地网络」/「本机应用」改为「允许」；批量部署用组策略或自检里的「一键放行浏览器」。不建议用 `--disable-features=LocalNetworkAccessChecks` 之类的启动参数关掉整个检查
- 「打印成功」表示已交给 Windows 打印队列，不等于纸一定已出

## 魔方 兼容（替代菜鸟打印组件）

魔方（`b.fbdshipping.com`）的「一票一件」等页面通过 `ws://localhost:13528` 调用菜鸟打印组件。菜鸟组件自动升级后 魔方 不再兼容，出现「系统检测打印插件未打开」或打不出面单。启用设置顶部的 **魔方兼容** 行后，本程序在同一个端口提供菜鸟组件的协议，网页**不用改**。

**前提：卸载菜鸟打印组件。** 端口 13528 只能有一个程序占用。

- 本机装有菜鸟组件时，本程序**默认不启用**魔方兼容（首次启动时托盘弹出提示），免得开机抢先占住 13528、让其他平台的菜鸟面单打不出（自检「魔方打印服务」会说明）。这台电脑如果只给魔方打印：卸载菜鸟组件，然后在设置里勾选 **魔方兼容**，保存。
- 已勾选、但菜鸟组件还在运行：本程序监听失败，托盘提示 `魔方:端口被占`，自检为 FAIL。在右下角托盘退出菜鸟组件，控制面板卸载（或至少关掉开机自启），再点托盘菜单 **重启服务**。
- 不是端口被占、而是其他原因启动失败（如公司电脑禁止程序监听端口）时，托盘显示 `魔方:启动失败`，自检给出错误码。

| 魔方 命令 | 本程序的处理 |
|-----------|--------------|
| `getPrinters` | 返回本机已安装的打印机；默认打印机为设置里选的那台（没选则为系统默认） |
| `print`（打印） | 立即回复成功，任务入队后台打印：下载模板和图片，按模板尺寸（mm）出纸，一个任务的多张面单合为一个打印作业 |
| `print`（预览：一票一件、「批量打印面单」） | 默认（**预览直接打印** 勾选）：立即入队出纸，魔方 弹出的窗口（本程序提供的 `http://localhost:13528/preview/…`）显示「已发送到打印机」并在 2 秒后自动关闭；选的打印机本机没装（拔掉或卸载了驱动）时**不打印**，窗口显示「没有找到可用的打印机」和 **打印** 按钮。取消勾选：只弹出预览，点页面上的 **打印** 按钮才出纸（也可 Ctrl+P） |
| 其他命令 | 回复成功，不做任何事 |

- 打印机：命令里指定的打印机本机装了就用它，否则用设置里选的
- 图片支持 PNG / JPEG / GIF / BMP / PDF（PDF 取第一页）。模板支持 `page` / `layout` / `image` / `text` / `barcode`（Code 128）/ `line` / `table` 元素，配货单、出库单、箱唛、UPC 条码纸等都能直接打印；表格超出一页时自动分页（重复表头和单号条码，标页码）。遇到不支持的元素会记为失败，原始命令写进日志，便于以后扩展（v1.3.0）
- **A4 单据单独分流**（v1.3.0，设置 **魔方兼容** 行）：勾选并选好 A4 打印机后，A4 尺寸的单据一律发往 A4 打印机，4×6 面单仍走热敏机；A4 打印机没选或拔掉时不会误打到热敏机。一个任务里面单和 A4 单据中途失败时记为「部分已打印」，重打只打没打出来的部分
- 魔方改了模板后约 30 秒内生效（本程序会向服务器确认模板是否更新；连不上服务器时沿用上次的模板）
- 队列持久化到 `logs/cainiao-print-queue.json`（及同目录的 `.journal` 追加日志），异常退出后重启可续打，已打完的不会重打
- 失败（模板/图片下载失败、模板不支持、打印机找不到、打印失败等）进入 **设置 → 失败日志**，来源标为 魔方，可选中后重打；同时托盘弹出气泡提示
- 设置里 **魔方兼容** 行的 **测试** 按钮会通过本机 13528 发一条与 魔方 相同格式的打印命令，并**等到真正打印完成**才报告结果（成功 / 失败原因 / 90 秒无结果），验证从协议到打印机的整条链路
- **只接受魔方的页面**：13528 只允许来自 `*.fbdshipping.com` 和本机（localhost）的网页连接，其他网站的连接会被拒绝并记入日志，防止别的网页借本程序打印或访问内网地址。魔方 换了地址（如用 IP 访问）时，在 `appsettings.json` 的 `CainiaoCompat.AllowedOrigins` 里加上该主机
- **同一张面单 30 秒内只打一次（宁可少打，不重复打）**：不管是自动打印的预览、正式打印命令、预览窗口的 **打印** 按钮，还是连点几次，同一张面单（同模板 + 同数据）还在排队或正在打印时一律不重复送，打完后 30 秒内也不再送。被拦下的：预览窗口显示「这张面单 30 秒内已经打印过，没有重复打印」后自动关闭，**打印** 按钮提示同样的话，运行日志记一条 `魔方 SKIP duplicate`。卡纸等需要重打时，过 30 秒再打即可。**打印失败**（打印机报错、下载失败等）的面单不计入，可以立即重打。设置里的 **测试** 按钮每次都是新样张，可以连续测试
- 防重记录和测试结果在保存设置（服务重建）后仍然保留
- 保存设置会重启服务；正在打的那一张由旧服务打完，新服务不会再打一遍（MZL 队列同样处理）
- 浏览器：程序启动时会把 `b.fbdshipping.com` 加入 Chrome/Edge 的本地网络放行策略（与 MZL 相同）；自检里的「一键放行浏览器」也包含它

## MZL 兼容性自检

MZL 点「打印运单」没反应时，点设置窗口右上角的 **⚙** 按钮。程序在后台**只读**检查（不会出纸、不改任何设置），结果逐行显示在 **自检日志** 页签：`[ OK ]` 通过、`[INFO]` 提示、`[WARN]` 警告、`[FAIL]` 失败，失败/警告项后面带「解决方案」。日志可 Ctrl+A、Ctrl+C 复制发给技术支持。

| 检查项 | 检查内容 |
|--------|----------|
| 兼容服务 | 8000 / 18000 / 8443 / 8444 是否都在监听 |
| 旧版 C-Lodop | 是否有正在运行、已安装或开机自启的真实 C-Lodop（会抢端口，MZL 的请求会被它接走） |
| 打印机 | MZL 兼容行是否选了打印机，本机是否装了它 |
| HTTP 脚本 | `localhost:8000/18000` 返回的是否是本程序的脚本 |
| 域名 | `localhost.lodop.net` 是否解析到 127.0.0.1（https 站点必需；路由器/DNS 的重绑定保护会屏蔽它） |
| 系统代理 | 系统代理或 PAC 是否会接管对 `localhost.lodop.net` 的访问 |
| HTTPS 证书 | 8443/8444 的证书是否被信任 |
| 浏览器 | Chrome / Edge 版本，是否已通过策略（`LocalNetworkAccessAllowedForUrls`）放行 MZL |
| 站点权限 | 读取浏览器配置里 MZL 站点的「本地网络 / 本机应用」权限（按用户配置分别判断，**仅供参考**） |
| 自动设置浏览器 | 本机是否允许程序写入浏览器策略；不允许只是程序不能自动放行，**不影响打印** |
| 浏览器请求 | 自程序启动以来，来自网页的请求是否真的到达本程序（在地址栏手动打开链接不计入） |
| 魔方打印服务 | 本程序是否在监听 13528；被占用时是否为菜鸟打印组件，并给出卸载步骤；因装有菜鸟组件而未启用时说明原因；其他启动失败给出错误码 |
| 魔方请求 | 自程序启动以来 魔方 页面是否连过来、是否发过打印命令（含最近一次的时间和来源） |

**典型用法：** 先点 ⚙ 看哪项不是 `[ OK ]` 并按提示处理；然后在 MZL 页面按 F5 刷新、点一次打印，再点 ⚙。「浏览器请求」一项能直接说明请求有没有到达本程序：没到达说明被浏览器拦截或域名/证书/代理有问题；到达了但没打印，则看运行日志和失败日志。

**一键放行浏览器：** 当「浏览器」一项出现警告时，自检日志上方的 **一键放行浏览器（需管理员）** 按钮可用。点击后弹出 Windows 管理员确认窗口，确认后把 MZL 的域名追加到 Chrome 和 Edge 的 `LocalNetworkAccessAllowedForUrls`（只追加，不覆盖已有条目），完成后**彻底关闭并重新打开浏览器**，再点 ⚙ 重新自检。脚本内容直接通过 PowerShell 命令行传入，不从磁盘读取文件，程序本身不需要管理员权限。若被公司的 AppLocker / 脚本禁用策略拦截，日志会提示让 IT 在组策略里添加同名策略。

## 测试

### REST（PowerShell，纯文本，以 4x6 默认端口 48212 为例）

```powershell
Invoke-WebRequest `
  -Uri "http://localhost:48212/LabelPrint" `
  -Method POST `
  -ContentType "text/plain" `
  -Body "N`nA20,20,0,4,1,1,N,`"Test`"`nP1`n"
```

### REST（JSON）

```powershell
$body = @{ epl = "N`nA20,20,0,4,1,1,N,`"Test`"`nP1`n" } | ConvertTo-Json
Invoke-WebRequest `
  -Uri "http://localhost:48212/LabelPrint" `
  -Method POST `
  -ContentType "application/json" `
  -Body $body
```

### REST（curl，端口决定尺寸/打印机）

访问哪个端口就打到哪种尺寸绑定的打印机，无需在请求里指定别名：

```bash
# 4x2 → 端口 48210（纯文本）
curl -X POST http://localhost:48210/LabelPrint \
  -H "Content-Type: text/plain" \
  --data-binary $'N\nA20,20,0,4,1,1,N,"Test"\nP1\n'

# 4x6 → 端口 48212（JSON）
curl -X POST http://localhost:48212/LabelPrint \
  -H "Content-Type: application/json" \
  -d '{"epl":"N\nA20,20,0,4,1,1,N,\"Test\"\nP1\n"}'

# 该尺寸打印类型设为 PDF 时 → 请求体为 PDF 文件的 Base64（示例文件见 samples/sample-label.pdf）
curl -X POST http://localhost:48212/LabelPrint \
  -H "Content-Type: text/plain" \
  --data-binary "$(base64 -w0 samples/sample-label.pdf)"
```

> 从其他机器调用时，把 `localhost` 换成设置界面顶部显示的本机 IP，并确保勾选了 **允许局域网访问**（需管理员）。

## 托盘菜单

| 菜单项 | 说明 |
|--------|------|
| 设置… | 打开配置窗口 |
| 重启服务 | 按当前配置重启 REST / MZL / 魔方 服务（卸载菜鸟组件后用它重新占用 13528） |
| 退出 | 关闭程序 |

托盘图标悬停提示显示 魔方 服务状态：`魔方:监听中` / `魔方:端口被占` / `魔方:启动失败` / `魔方:未启用`。魔方 打印失败时弹出气泡（连续失败时最多 30 秒一次，显示累计条数）。

## 项目结构

```
LabelPrinter/
├── Program.cs / TrayApplicationContext.cs / SettingsForm.cs / Config.cs
├── PrintHostService.cs / FileLog.cs
├── PreviousInstance.cs             # 重复启动时识别并接管旧版
├── Services/
│   ├── RestPrintListener.cs
│   ├── LodopCompatListener.cs      # C-Lodop 兼容 HTTP/HTTPS
│   ├── LodopPrintQueue.cs          # 入队 + 串行打印 + 落盘续打
│   ├── LodopQueueStore.cs / LodopFailureStore.cs / LodopFailureReport.cs
│   ├── LodopCompatCertificate.cs / LodopLoopbackHttpsServer.cs
│   ├── MzlSelfCheck.cs             # MZL 兼容性自检 + 一键放行浏览器
│   ├── BrowserSitePermissions.cs   # 读取浏览器站点权限
│   ├── LodopRequestStats.cs        # 统计来自网页的请求
│   ├── CainiaoCompatListener.cs    # 魔方：ws://localhost:13528 菜鸟组件协议 + 预览页
│   ├── CainiaoProtocol.cs / CainiaoTemplate.cs    # 命令解析、CPML 模板解析
│   ├── CainiaoJobRunner.cs / CainiaoPrintQueue.cs # 下载模板与图片、入队串行打印、落盘续打
│   ├── CainiaoPreviewStore.cs / CainiaoRequestStats.cs / CainiaoWsClient.cs / CainiaoFailure.cs
│   ├── JsonListFile.cs             # 落盘 JSON 列表（魔方 / MZL 队列文件）
│   ├── QueueJobClaims.cs           # 重启服务时防止同一任务被打两次
│   ├── CainiaoComponentDetector.cs # 检测本机是否装有菜鸟打印组件
│   └── NetworkHelper.cs / BrowserLocalAccessPolicy.cs
├── Printing/                       # PrintModel、RAW、LPT、样张生成、CainiaoImagePrinter 等
└── LabelPrinter.Tests/             # xUnit 单元测试
```

## 常见问题

**MZL「打印运单」没反应**

- **先点设置窗口右上角的 ⚙ 做自检**，按失败/警告项后面的解决方案处理（见上文「MZL 兼容性自检」）
- 确认设置里 **MZL 兼容** 已启用并选了打印机，点该行 **测试**（测试能出纸，说明程序和打印机没问题，问题在浏览器到程序这一段）
- 浏览器与本程序同一台电脑、同一个 Windows 用户；不要同时装真实 C-Lodop
- https 站点：确认域名 `localhost.lodop.net` 能解析、证书已信任，必要时重启浏览器
- Chrome / Edge 拦截本机访问：在 MZL 页面把「本地网络 / 本机应用」设为「允许」，或用自检里的「一键放行浏览器」
- 打开设置 → 运行日志 / 失败日志，或查看 `logs/labelprinter-<日期>.log`

**REST 接口无法访问**

- 确认对应尺寸的 `Enabled` 为 `true`（禁用的尺寸不会监听端口）
- 确认使用的是该尺寸对应的端口（默认 4x2=`48210`，4x3=`48211`，4x6=`48212`）
- 默认 `AllowLanAccess` 为 `false`，仅监听 `http://localhost:<port>/`，其他机器无法访问
- 若需其他机器访问，将 `AllowLanAccess` 设为 `true`（此时绑定 `http://+:<port>/`），并以管理员身份运行，或提前执行 `netsh http add urlacl url=http://+:<port>/ user=Everyone`
- 查看 `logs/labelprinter-<日期>.log`，端口被占用或权限不足时监听会失败并记录错误

**魔方 打不出面单 / 提示「系统检测打印插件未打开」**

- 托盘提示是 `魔方:端口被占`：菜鸟打印组件还在运行，退出并卸载它，再点托盘 **重启服务**
- 点设置窗口右上角 ⚙ 自检，看「魔方打印服务」「魔方请求」两项
- 点 **魔方兼容** 行的 **测试**：能出纸说明程序和打印机没问题，问题在浏览器到程序这一段（浏览器放行，见自检「浏览器」项）
- 能连上但没出纸：看 设置 → 失败日志（来源 魔方）和运行日志里 `魔方 FAIL` 开头的行

**打印任务被跳过 / 没有打印**

- 在设置中确认该尺寸已选择正确的打印机（Windows 打印机名称，或 `LPT1`/`LPT2`/`LPT3`）
- 使用对应尺寸行的 **测试** 按钮验证驱动与 RAW/LPT 打印是否正常

## 许可证

内部使用。
