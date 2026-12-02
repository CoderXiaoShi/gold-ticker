# GoldTicker 设计文档

> 本文是 Windows 版与 macOS 版**共同的设计规格说明**。日常使用与构建步骤见各平台 README；本文回答的是"为什么这样设计"与"以后怎么改"。
>
> - Windows 版使用文档：[README.md](README.md)
> - macOS 版使用文档：[mac/README.md](mac/README.md)

---

## 1. 设计目标与约束

### 1.1 目标

| 目标 | 量化指标 |
|---|---|
| 桌面悬浮实时金价 | 可自由拖动、置顶、不占任务栏/Dock |
| 极致轻量 | Windows 实测常驻私有内存 ~3–8 MB；macOS 预期 20–40 MB（AppKit 底线）；冷启动 <100 ms（Windows） |
| 零第三方运行时依赖 | 不引入 Electron / WebView2 / Flutter / Qt / Python；Windows 单文件 exe <60 KB |
| 数据可靠 | 多源自动容灾 + 24h 人民币折算，免费免 Key 接口 |

### 1.2 非目标（明确的取舍）

- **不做跨平台单一代码库。** 跨平台框架（Electron ≈150–300 MB、Flutter ≈50–100 MB、Qt ≈30–60 MB）都会引入重型运行时，违背轻量目标；因此接受"两个独立原生实现 + 双份维护"的代价（维护对照见 §9）。
- **不做 K 线、图表、历史数据**等重功能——悬浮窗只做"当前价 + 涨跌"。
- **不内置自动更新**——单文件程序，覆盖即更新。

---

## 2. 总体架构

### 2.1 平台实现对照

| 维度 | Windows 版 | macOS 版 |
|---|---|---|
| 语言 | C#（.NET Framework 4.x 内置编译器） | Swift 5.5+ |
| UI 框架 | 纯 Win32 API（P/Invoke，无 WinForms/WPF） | AppKit（无 Storyboard/Xcode 工程） |
| 窗口形态 | `WS_POPUP + WS_EX_LAYERED\|TOOLWINDOW\|NOACTIVATE` | `NSPanel`（`borderless + nonactivatingPanel`），`LSUIElement` 无 Dock 图标 |
| 透明/毛玻璃 | GDI+ 离屏绘制 + `UpdateLayeredWindow` 逐像素 Alpha | `NSVisualEffectView`（`.hudWindow`/`.menu` 材质） |
| 网络栈 | 原生 WinHTTP（继承系统代理，TLS 1.2/1.3） | `URLSession`（ephemeral 配置） |
| DNS 安全校验 | `ws2_32` `GetAddrInfoW` | Darwin `getaddrinfo` |
| 配置存储 | INI（`%LOCALAPPDATA%\GoldTicker\config.ini`） | UserDefaults（`com.goldticker.widget` 域） |
| 开机自启 | 注册表 `HKCU\...\Run` | LaunchAgent（`~/Library/LaunchAgents/com.goldticker.widget.plist`） |
| 单实例 | 命名 Mutex + `FindWindow` + 窗口消息唤出 | `flock` 文件锁 + `DistributedNotificationCenter` 唤出 |
| 托盘/状态栏 | `Shell_NotifyIcon`（代码生成金色 Au 图标） | `NSStatusItem`（代码绘制金色 Au 图标） |
| 高分屏 | Per-Monitor DPI Awareness V2，`WM_DPICHANGED` 动态响应 | 系统自动（Retina 由 AppKit 处理） |
| 构建 | `build.bat` → 系统自带 `csc.exe`，单文件 `GoldTicker.exe` | `build.sh` → `swift build -c release` + 组装 `GoldTicker.app` |

### 2.2 "共享规格、独立实现"

两个版本**不共享任何代码**。共享的是这份设计文档所描述的规格：数据链路（§3）、安全模型（§4）、UI 行为（§5）、配置语义（§8）。修改规格时按 §9 的对照表在两边同步实现。

---

## 3. 数据链路设计

### 3.1 数据源（免费免 Key，均为公开行情接口）

| 优先级 | 源 | 用途 | 单次请求 |
|---|---|---|---|
| 主源 | 东方财富 `push2.eastmoney.com` | 全部 6 品种 + 美元离岸汇率，一次拿齐 | <1 KB |
| 备源 1 | 新浪财经 `hq.sinajs.cn`（需 `Referer: https://finance.sina.com.cn/`） | 同上（文本协议） | <2 KB |
| 备源 2 | Gold-API `api.gold-api.com/price/XAU` | 仅国际现货，最后兜底 | <0.3 KB |

请求 URL 常量：主源为
`https://push2.eastmoney.com/api/qt/ulist.np/get?fltt=2&fields=f2,f3,f4,f12,f14,f15,f16,f17,f18&secids=118.AU9999,118.AUTD,113.aum,122.XAU,101.GC00Y,133.USDCNH`

### 3.2 主源字段映射（东方财富，JSON）

| 字段 | 含义 | 用法 |
|---|---|---|
| `f12` | 证券代码 | 品种路由（AU9999/AUTD/aum/XAU/GC00Y/USDCNH） |
| `f2` | 最新价 | 主价格；休市返回 `"-"` 时回退 `f18` 昨收 |
| `f3` | 涨跌幅 % | 显示 |
| `f4` | 涨跌额 | 显示（缺失时用 `f2−f18` 补算） |
| `f15` / `f16` | 最高 / 最低 | 备用展示 |
| `f18` | 昨收 | 涨跌基准 |
| `f14` | 名称 | 未使用（本地品种表自带中文标签） |

### 3.3 备源 1 字段映射（新浪，逗号分隔文本）

| 代码 | 现价 | 最高 | 最低 | 昨收 |
|---|---|---|---|---|
| `gds_AU9999` / `gds_AUTD` / `hf_XAU` / `hf_GC` | [0] | [4] | [5] | [7] |
| `nf_AU0`（沪金） | [8]（回退 [5]） | [3] | [4] | [10]（回退 [5]） |
| `fx_susdcnh`（汇率） | [8]（回退 [1]） | — | — | — |

注：新浪返回 GBK 编码。解析只用其中 ASCII 数字段，Windows 版按 UTF-8 解码、Mac 版按 Latin-1 解码（保证永不因编码失败）。

### 3.4 容灾状态机

```
启动 → Connecting(灰) ─fetch→ Live(绿, 主源) ─失败→ Sina → Fallback(黄)
                                   │ 全部失败                    │ 成功 → Fallback(黄)
                                   ↓                             ↓
                             保留上次有效价 → Offline(红, 自动重试)
```

- **保留上一有效价**：某品种本次无效但上次有效 → 沿用上次价格、tick 方向清零（休市/接口缺字段时价格不跳变）。
- **汇率沿用**：本次请求无汇率但上次有 → 沿用，保证 24h 折算始终可用。
- 状态点颜色：绿 = 主源实时，黄 = 备用源，红 = 离线重试中，灰 = 连接中。

### 3.5 24 小时人民币折算品种（"国际折算"）

```
折算价(¥/g) = XAU/USD × USD/CNH ÷ 31.1034768（金衡盎司→克）
涨跌额/幅  = 用 XAU 昨收同公式折算后作差（无昨收时按 changePercent 反推）
```

意义：国内交易所休市/夜盘时段，该品种仍随国际金价 + 实时汇率 24 小时波动。

### 3.6 Tick 方向与闪烁提示

- 与上一有效快照比较：`price > prev+1e-4 → +1`，`< prev−1e-4 → −1`。
- 触发 650 ms 闪烁窗口：主价格短暂变色并带 `▲/▼`，到时自动恢复。

### 3.7 刷新调度（非重入）

- Windows：`System.Threading.Timer` + `Interlocked.CompareExchange` 防重入；首拉 80 ms 后，随后按配置周期（3/5/10/30 s，默认 5 s）。
- macOS：`Timer`（`tolerance 0.5 s` 省 CPU）+ `isFetching` 标志防重入。
- 拉取在线程池执行，结果经窗口消息（`WM_APP_DATA_UPDATED`）/ 主队列 `DispatchQueue` 回到 UI 线程渲染。

### 3.8 今日分时走势（内嵌走势行，目前仅 Windows 版）

- **接口**：东方财富分时 `push2his.eastmoney.com/api/qt/stock/trends2/get`，`secid` 与行情主源同一套映射（118.AU9999 / 118.AUTD / 113.aum / 122.XAU / 101.GC00Y）；`fields2=f51,f52,f53`（时间/开/价）；`fields1` 保留全集以返回 `preClose`（昨收基准）。`ndays=1`。
- **返回格式**：`"yyyy-MM-dd HH:mm,open,price[,…]"` 分钟级数组 + `data.preClose`。
- **日历日过滤**：仅保留日期 = 今天的点 → X 轴固定为今日 **00:00 → 24:00**（分钟刻度映射 0..1440）。SGE 夜盘昨晚 20:00 后的部分属于昨一自然日，由次日在 00:00–02:30 段展示。
- **国际折算品种**：取 `122.XAU` 分时，逐点乘 `LatestUsdCnh ÷ 31.1034768` 折算为 ¥/g（近似值，忽略日内汇率波动）。
- **刷新**：窗口可见时每 30 s 拉取；失败且无任何数据时 5 s 快速重试；切品种立即重拉；HTTP 读缓冲已改为每请求独立分配，允许与行情并发抓取。
- **链路兜底**：分时接口偶发服务端抖动/代理链路重置，抓取会话依次尝试 **代理 → 直连 → 代理**（独立 NO_PROXY WinHTTP 会话），大幅提升弱代理环境成功率。
- **与行情互不影响**：走势数据失败不影响悬浮窗报价；界面显示错误态与自动重试提示，旧数据保留展示。

---

## 4. 网络安全设计

### 4.1 URL 校验（发请求前，两层）

1. **静态层**：仅允许 `http`/`https` scheme；拒绝 userinfo（`user@host`）；拒绝控制字符/空白；空 host 拒绝。
2. **解析层**：对 host 做真实 DNS 解析（`GetAddrInfoW` / `getaddrinfo`），**逐个 IP 地址**校验，全部通过才放行。

### 4.2 拒绝的地址范围

| 类别 | IPv4 | IPv6 |
|---|---|---|
| 未指定/本网段 | `0.0.0.0/8` | `::` |
| 环回 | `127.0.0.0/8` | `::1`；IPv4-mapped `::ffff:0:0/96`（递归查 IPv4 表） |
| 私有 | `10/8`、`172.16/12`、`192.168/16` | `fc00::/7`（ULA） |
| 链路本地/元数据 | `169.254/16`（含云元数据 169.254.169.254） | `fe80::/10`、site-local `fec0::/10` |
| CGNAT/NAT64 | `100.64/10` | `64:ff9b::/96`（递归查 IPv4 表） |
| 保留/测试/文档 | `192.0.0/24`、`192.0.2/24`、`198.18/15`、`198.51.100/24`、`203.0.113/24`、`≥224`（组播+保留） | `ff00::/8`（组播）、`2001:db8::/32`（文档）、`100::/64`（discard） |
| 本地域名 | `localhost` 及其后缀变体、`*.localhost`、`*.local`、`*.internal`、`*.home.arpa` | 同左 |

### 4.3 重定向策略

**禁止自动重定向**（WinHTTP `REDIRECT_POLICY_NEVER` / URLSession delegate 返回 nil）——重定向目标不经过 §4.1 的安全校验，因此一律不跟随，宁可切备源。

### 4.4 请求行为约束

- 超时：Windows 解析 3 s / 连接 4 s / 发送 4 s / 接收 5 s；macOS 请求 8 s / 整体资源 20 s。
- 响应体大小上限：Windows 64 KB（防异常接口撑爆内存）。
- TLS：Windows 显式要求 TLS 1.2/1.3（旧系统不支持 1.3 时自动降 1.2）。
- 无 Cookie、无凭据、GET-only。

---

## 5. UI 与渲染设计

### 5.1 布局（逻辑像素，双平台一致）

| 模式 | 尺寸 | 内容 |
|---|---|---|
| 双行（默认） | 238×76 / Mac 250×76 | 主行：状态点 + 品种·单位 + 时间 / 大字价格 + 涨跌徽章；分隔线；副行：副品种名 + 价格 + 涨跌% |
| 极简胶囊 | 200×38 / Mac 204×40 | 状态点 + 短标签 + 价格 + 涨跌%（单行） |

副品种规则：主品种是国际金（伦敦金/COMEX）时副品种=黄金9999，否则副品种=伦敦金。

### 5.2 主题与配色

| 主题 | 背景 | 主价格 | 点缀/边框 |
|---|---|---|---|
| 深色磨砂（默认） | Win32 自绘深色渐变 / Mac `hudWindow` 毛玻璃 | 近白 | 金色 accent bar，hover 金色描边 |
| 黑金典雅 | 近黑 | 金色 | 金色系边框/分隔 |
| 浅色简约 | Win32 自绘浅色渐变 / Mac `menu` 毛玻璃 | 深灰 | 暗金点缀 |

涨跌色：默认**红涨绿跌**（国内习惯），可切**绿涨红跌**（国际习惯）——同一套色值由 `RedUpGreenDown` 开关决定方向语义。

### 5.3 拖拽与吸附

- 左键拖动，位移 >3 px 才算拖拽（避免误拖）。
- 距屏幕可视边缘 12 px 内自动吸附四边；Mac 版切换模式时若窗口在屏幕右半侧保持右缘锚定。
- 位置持久化；启动时校验位置所在屏幕存在，防拔掉显示器后"丢窗口"。

### 5.4 其他交互

- **双击克数区域**：弹出**原生 EDIT 输入框**编辑持有克数（单击该区域仍为拖动浮窗）。
  - 输入框为独立顶层弹出窗口（`WS_POPUP + TOPMOST + TOOLWINDOW`），内嵌 ANSI 版 EDIT 子控件，精确定位覆盖卡片克数行；深色主题配色经宿主 `WM_CTLCOLOREDIT` 提供，金色细边框。
  - 能力全部原生：方向键移动光标、Home/End、Shift+方向/双击选中、Ctrl+C/V、回车确认、Esc 取消、失焦自动提交、无效输入保持原值；打开时自动全选可直接覆盖输入。
  - 数字输入禁用 IME（`ImmAssociateContext(hwnd, NULL)`），避免中文输入法截获数字键。
  - **实现注意**：① 子类化 EDIT 的委托 thunk 被 Windows 视为 ANSI 过程，故 EDIT 必须用 `CreateWindowExA` 创建，否则 Unicode/ANSI 编组转换会丢字符（读 "20" 得 "2"）；② `WM_COMMAND` 通知码在 `HIWORD(wParam)`，控件句柄在 `lParam`，不可混用；③ 读取文本用 `WM_GETTEXTLENGTH + WM_GETTEXT`（`AllocHGlobal + PtrToStringUni`），且不得在宿主隐藏前读取。
- **双击（克数区域外）**：双行 ↔ 极简胶囊切换。
- **右键悬浮窗 / 托盘图标**：完整设置菜单（品种 6 选 1、模式、今日走势开关、主题、配色习惯、不透明度 5 档、频率 4 档、置顶、鼠标穿透、自启、立即刷新、隐藏/显示、重置位置、退出）。
- **鼠标穿透**开启后悬浮窗不响应鼠标，从托盘/状态栏菜单可关闭（防自锁）。
- 悬浮窗不抢焦点（`WS_EX_NOACTIVATE` / `nonactivatingPanel`），点击其他窗口不受影响。

### 5.5 内嵌今日走势行（目前仅 Windows 版）

- **形态**：不做独立窗口——在双行模式卡片底部内嵌一条迷你分时走势（卡片 96 → 138 逻辑像素，仅加高 42：分隔线 + 绘图区，无行头文字）；极简胶囊模式下自动隐藏。菜单「今日走势」开关，状态持久化（`ShowTrendChart`，默认开）。
- **布局**：分隔线 → 绘图区（约 226×38：纵向淡网格每 6 小时、昨收金色虚线基准、曲线下同色渐变填充、收盘点光晕圆点、X 轴刻度 00:00/12:00/24:00 以 8.5 px 半透明叠加在图内底部——零额外高度）。X 轴固定今日 00:00 → 24:00（分钟 0..1440 线性映射）。
- **曲线**：按日涨跌方向取色（红涨绿跌/绿涨红跌随全局开关）。
- **悬浮交互**：`WM_MOUSEMOVE` → 光标逻辑坐标落在绘图区内 → 二分查找最近分钟点 → 竖向十字虚线 + 圆点 + 提示框（**时间 / 相对昨收涨跌% / 该时刻价格 / 今日最高·最低**，颜色跟随方向）；提示框近边缘自动翻转避让；`WM_MOUSELEAVE` 清除。
- **刷新**：30 s 周期定时器（仅在双行 + 开启时拉取）；切品种/立即刷新立即重拉；无数据时 5 s 快速重试；抓取会话依次尝试 代理 → 直连 → 代理（见 §3.8），旧数据保留展示。
- **不抢焦点/不额外占屏**：无独立窗口、无额外托盘/任务栏占用，随浮窗一起拖动与吸附。

---

## 6. 轻量化策略与实测

### 6.1 Windows（实测）

| 指标 | 数值 | 手段 |
|---|---|---|
| 二进制体积 | 72,704 B（~71 KB，含内嵌走势行） | 仅引用 `mscorlib`+`System.Drawing`；`/optimize+`；无资源文件（托盘图标代码生成） |
| 任务管理器私有工作集 | 裁剪前 ~8.55 MB → **~3.13 MB**（悬浮窗主体；走势图渲染另占少量 GC 堆，数据渲染后自动裁剪） | 启动 2.5 s 后 `SetProcessWorkingSetSize(-1,-1)` 一次性裁剪；走势图数据渲染后同样裁剪 |
| GDI / USER 句柄 | 23 / 27，跨刷新**零增长** | GDI 句柄按帧严格 Create/Delete 配对；字体按 DPI 缓存复用 |
| 重型组件 | **未加载** WinForms/WPF/Webview2/System.Xml/System.Configuration | 窗口/菜单/托盘全走 P/Invoke |
| 网络内存 | 每请求独立 16 KB 读缓冲 + 65536 B 上限（允许行情与走势并发） | 手写 JSON/文本解析，无反序列化框架 |

### 6.2 macOS（预期，待真机验证）

- `LSUIElement` accessory 模式；`URLSession` ephemeral（无磁盘缓存）；Timer 宽容度 0.5 s。
- 预期常驻 20–40 MB（AppKit/Swift 运行时底线，仍远低于 Electron）。

---

## 7. 生命周期

| 阶段 | Windows | macOS |
|---|---|---|
| 启动 | DPI 感知 → Mutex（`Local\GoldTicker_SingleInstance_v1`） | `--test-fetch` 先行 → `flock(run.lock)` |
| 已有实例时 | `FindWindow` 找窗 → `WM_APP_SHOW_EXISTING` 唤出，自身退出码 0 | `DistributedNotificationCenter` 发 `com.goldticker.showExisting`，自身退出 |
| 退出 | 菜单退出 → `DestroyWindow` → 删托盘图标 → 干净退出（实测 ExitCode 0） | 菜单退出 → `NSApp.terminate`（文件锁随进程自动释放） |

---

## 8. 配置项参考

| 项 | Windows 键（INI） | macOS 键（UserDefaults） | 默认 | 合法值 |
|---|---|---|---|---|
| 主品种 | `PrimaryInstrument` | `PrimaryInstrument` | 0（黄金9999） | 0–5 |
| 极简模式 | `CompactMode` | `CompactMode` | false | bool |
| 主题 | `Theme` | `Theme` | 0（深色磨砂） | 0–2 |
| 红涨绿跌 | `RedUpGreenDown` | `RedUpGreenDown` | true | bool |
| 不透明度 | `Opacity` | `Opacity` | 235 / 0.92 | Win 110–255；Mac 0.45–1.0 |
| 刷新秒 | `RefreshSeconds` | `RefreshSeconds` | 5 | 3/5/10/30 |
| 置顶 | `AlwaysOnTop` | `AlwaysOnTop` | true | bool |
| 鼠标穿透 | `ClickThrough` | `ClickThrough` | false | bool |
| 显示走势图 | `ShowTrendChart` | （待同步） | false | bool |
| 窗口位置 | `WindowX`/`WindowY`（+`HasSavedPosition`） | 同左 | 无（右上角） | 像素坐标 |
| 自启状态 | 注册表 `HKCU\...\Run` 值 `GoldTicker` | `~/Library/LaunchAgents/com.goldticker.widget.plist` | 关 | — |

菜单中的不透明度 5 档对应：Win 255/235/204/166/128，Mac 1.0/0.92/0.8/0.65/0.5。

---

## 9. 双平台维护对照表

规格变更时需同步修改的位置（**这是双实现架构的主要成本**）：

| 改动场景 | Windows（C#） | macOS（Swift） |
|---|---|---|
| 新增/调整品种 | `Config.cs`（枚举/标签）+ `GoldDataService.cs`（映射+解析） | `AppConfig.swift`（枚举）+ `DataService.swift`（映射+解析） |
| 数据源 URL/字段变化 | `GoldDataService.cs`（常量 + Parse 系列） | `DataService.swift`（常量 + parse 系列） |
| 容灾/折算/状态机逻辑 | `GoldDataService.cs`（CommitSnapshot/EnsureConverted） | `DataService.swift`（commit/ensureConverted） |
| 安全校验规则/网段 | `GoldDataService.cs`（ValidatePublicHttpUrl + IsBlocked*） | `DataService.swift`（validatePublicHttpURL + isBlocked*） |
| 布局/尺寸/渲染 | `FloatingWindow.cs`（逻辑常量 + DrawDual/DrawCompact） | `PanelController.swift`（尺寸常量 + applyLayout/render） |
| 主题配色 | `ThemePalette.cs`（共享） | `PanelController.swift`（palette()） |
| 今日走势行 | `FloatingWindow.cs`（内嵌绘制 + 悬浮）+ `GoldDataService.FetchIntradayTrend` + `TrendData.cs` | **待同步**（见 §3.8/§5.5 规格与 §10.3 说明） |
| 克数原生编辑框 | `FloatingWindow.cs`（`EnsureGramsEditor`/`GramsBoxProc`/`GramsHolderProc`，ANSI EDIT + 委托子类化） | 同左（macOS 用 NSTextField + delegate 即可，无 A/W 问题） |
| 菜单项 | `FloatingWindow.cs`（ShowContextMenu + 命令 ID） | `PanelController.swift`（fillMenu + @objc 动作） |
| 开机自启 | `Config.cs`（注册表） | `AppConfig.swift`（LaunchAgent） |
| 自检用例 | `Program.cs`（RunSelfTest） | `SelfTest.swift` |

---

## 10. 测试与验收

### 10.1 `--test-fetch` 自检（两平台输出对齐）

1. 9 项 URL/主机安全拦截（localhost、127.0.0.1、[::1]、10/172.16/192.168 网段、169.254.169.254 元数据、`file://`、`ftp://`）——应全部被拒绝。
2. 主源（东方财富）实测抓取——黄金9999 与伦敦金必须同时有效。
3. 备源 1（新浪）实测抓取——同上。
4. 统一入口 `FetchLatest`——健康状态 ≠ 离线，且"国际折算"品种有效（验证汇率+公式）。
5. 今日分时走势（`FetchIntradayTrend`）——点数 > 0、时间升序、High/Low > 0；输出首末点时间与价格、昨收基准。

### 10.2 Windows 实测记录（2026-12-01，本机）

- 编译：系统 `csc.exe` 0 警告 0 错误（`/warnaserror+`）。
- 全部自检 PASS；主源/备源/折算数据正常。
- 运行态：任务管理器私有工作集 8.55 MB → 裁剪后 **3.13 MB**；GDI 23 / USER 27 恒定；无重型 DLL 加载。
- 单实例：二次启动立即退出（ExitCode 0）；`WM_CLOSE` 干净退出（ExitCode 0），托盘图标随进程移除。

### 10.3 macOS 验证状态

- 源码结构自检（括号/引号/注释配对）已通过。
- **尚未在真实 Mac 上编译与运行**（AppKit 无法在 Windows 交叉编译）——首次 `bash build.sh` 后运行 `--test-fetch` 完成同样 4 组验收；若编译报错，反馈完整输出即可修正。
