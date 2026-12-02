# GoldTicker for macOS（Swift + AppKit 原生超轻量悬浮金价）

Windows 版 GoldTicker 用的是「C# + 纯 Win32 API」；macOS 版延续同一思路，采用 **Swift + AppKit 原生框架**：不用 Electron / WebView，不需要 Xcode 工程文件，构建产物是单个原生二进制 `GoldTicker.app`。

> 两平台共享同一份设计规格（数据链路、安全模型、UI 行为、配置语义），完整说明见 **[../DESIGN.md](../DESIGN.md)**。

> 环境要求：macOS 11+，仅需 Apple 命令行工具（无需完整 Xcode）。

## 构建（3 条命令）

```bash
xcode-select --install     # 安装 Command Line Tools（已装可跳过）
cd mac
bash build.sh              # swift build + 组装 GoldTicker.app
```

构建完成后：

```bash
open GoldTicker.app                                    # 运行
./GoldTicker.app/Contents/MacOS/GoldTicker --test-fetch  # 自检（行情抓取 + URL 安全校验）
```

- 状态栏出现金色 **Au** 图标，屏幕右上角出现毛玻璃悬浮卡片
- `LSUIElement=true`：无 Dock 图标、不占应用切换器，与 Windows 版 `WS_EX_TOOLWINDOW` 行为一致
- 单实例保护：重复启动只唤出已有悬浮窗

## 交互操作（与 Windows 版一致）

| 操作 | Windows 版 | macOS 版 |
|---|---|---|
| 拖动 | 左键拖动 + 屏幕边缘吸附 | 左键拖动 + 边缘吸附（12pt 内自动贴合） |
| 切换模式 | 双击悬浮窗 | 双击悬浮窗（双行 ↔ 极简胶囊） |
| 菜单 | 悬浮窗/托盘右键 | 悬浮窗右键 / 点击状态栏 Au 图标 |
| 品种 | 6 个品种 + 24h 人民币折算 | 同左 |
| 主题 | 深色磨砂 / 黑金典雅 / 浅色简约 | 同左（深色主题用系统原生毛玻璃 `NSVisualEffectView`） |
| 涨跌色 | 红涨绿跌 / 绿涨红跌 | 同左 |
| 不透明度 | 100/92/80/65/50% | 同左 |
| 刷新频率 | 3/5/10/30 秒 | 同左 |
| 置顶 / 鼠标穿透 | 支持 | 支持（穿透后从状态栏图标关闭） |
| 今日走势图 | ✅ 分时曲线 + 悬浮十字线提示（30s 自动刷新） | ⏳ **待同步**（规格见 [../DESIGN.md](../DESIGN.md) §3.8/§5.5） |
| 开机自启 | HKCU Run 注册表 | LaunchAgent（`~/Library/LaunchAgents/com.goldticker.widget.plist`） |

## 数据来源与容灾（与 Windows 版完全一致）

1. **主源**：东方财富实时行情（一次请求获取黄金9999 / 黄金T+D / 沪金主连 / 伦敦金 XAU / COMEX / 美元离岸汇率）
2. **备源 1**：新浪财经（自动降级）
3. **备源 2**：Gold-API 国际现货金价
4. **24h 折算**：`XAU/USD × USD/CNH ÷ 31.1034768` 实时算出「国际折算 元/克」
5. **安全校验**：仅允许 http/https；发请求前用 `getaddrinfo` 实际解析 host 并拒绝环回/私有/保留网段；禁止自动重定向
6. 状态点：**绿** = 主源实时，**黄** = 备用源，**红** = 离线重试中

## 文件结构

```
mac/
├── Package.swift          # SwiftPM 清单（单 executable target）
├── build.sh               # 一键构建 + 组装 .app
└── Sources/
    ├── main.swift          # 入口：--test-fetch、单实例锁、accessory 模式启动
    ├── AppDelegate.swift   # 启动装配 + 跨实例 DistributedNotification 唤出
    ├── AppConfig.swift     # UserDefaults 配置 + LaunchAgent 开机自启
    ├── DataService.swift   # URLSession 抓取、安全校验、解析、容灾、折算
    ├── PanelController.swift # 毛玻璃悬浮窗、拖拽吸边、状态栏图标与菜单
    └── SelfTest.swift      # --test-fetch 自检（与 Windows 版输出对齐）
```

## 配置与卸载

- 配置存储：`defaults` 域 `com.goldticker.widget`（`~/Library/Preferences/com.goldticker.widget.plist`）
- 开机自启：`~/Library/LaunchAgents/com.goldticker.widget.plist`
- 卸载：菜单取消勾选「开机自动启动」→ 退出程序 → 删除 `GoldTicker.app`，可再执行 `defaults delete com.goldticker.widget` 清理配置

## 已知限制

- AppKit 程序**只能在 macOS 上编译**（无法在 Windows 上交叉构建）。本工程源码由 AI 在 Windows 上编写，尚未在真实 Mac 上编译运行过；首次构建若出现编译错误，把 `bash build.sh` 的完整输出发回即可修正。
- 常驻内存预期：AppKit + Swift 原生应用通常在 20–40 MB 量级（远低于 Electron 150 MB+，但会略高于 Windows 版纯 Win32 的 3–8 MB）。
