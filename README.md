# GoldTicker — 超轻量 Windows 实时黄金价格桌面悬浮窗

单文件原生 Win32 桌面悬浮小工具，无 Electron / WebView2 / Python 运行时依赖，启动快、常驻内存极低。

## 架构概览

- **技术栈**：C# + 纯 Win32 API（P/Invoke）+ WinHTTP + GDI+，仅引用 `mscorlib` 与 `System.Drawing`
- **渲染**：`WS_EX_LAYERED` + `UpdateLayeredWindow` 逐像素 Alpha 抗锯齿圆角，Per-Monitor DPI V2
- **网络**：原生 WinHTTP（自动继承系统代理与 TLS 1.2/1.3），主源东方财富 → 新浪 → Gold-API 自动容灾
- **实测指标**：单文件 54.5 KB；任务管理器私有工作集裁剪后约 3 MB（裁剪前约 8.5 MB）；GDI/USER 句柄跨刷新零增长

> 完整设计规格（数据链路字段映射、安全模型、内存策略、配置项参考、双平台维护对照）见 **[DESIGN.md](DESIGN.md)**。

## 快速使用

直接双击运行 `GoldTicker.exe` 即可在桌面右上角悬浮显示实时金价（不占任务栏，自动常驻系统托盘金色 `Au` 图标）。

### 交互操作
- **左键拖动**：自由移动悬浮窗，靠近屏幕边缘自动吸附并记忆位置
- **左键双击**：在「双行模式（国内 + 国际）」与「极简胶囊」之间快速切换
- **右键悬浮窗 / 右键托盘图标**：打开设置菜单
  - **显示品种**：黄金9999（`¥/g`）、黄金T+D（`¥/g`）、沪金主连（`¥/g`）、国际伦敦金（`$/oz`）、国际折算金价（24h 实时 `¥/g`）、COMEX 黄金（`$/oz`）
  - **外观主题**：深色磨砂（默认）、黑金典雅、浅色简约
  - **涨跌配色**：红涨绿跌（默认）/ 绿涨红跌
  - **不透明度**：100% / 92% / 80% / 65% / 50%
  - **刷新频率**：3 秒 / 5 秒（默认）/ 10 秒 / 30 秒
  - **窗口始终置顶**、**鼠标穿透**（开启后可通过托盘菜单关闭）、**开机自动启动**
- **单击托盘图标**：唤出或恢复隐藏的悬浮窗

## 数据来源与容灾
1. **主数据源**：东方财富实时行情接口（单次 <1 KB 请求同时获取 `Au99.99`、`Au(T+D)`、沪金主连、`XAU/USD`、`COMEX` 与 `USD/CNH` 实时汇率）
2. **备用源 1**：新浪财经实时行情接口（主源异常时自动切换）
3. **备用源 2**：Gold-API 国际现货金价接口
- 状态指示点：**绿点**=主源实时，**黄点**=备用源，**红点**=离线重试中

## 配置文件位置
`%LOCALAPPDATA%\GoldTicker\config.ini`

## 重新编译（零外部依赖）
双击或执行 `build.bat`（直接调用 Windows 内置 `.NET Framework 4.x csc.exe`）：

```bat
build.bat
```

## 命令行自检（测试行情抓取与 URL 校验）
```bat
GoldTicker.exe --test-fetch
```

## 源码结构

| 文件 | 职责 |
|---|---|
| `src/NativeMethods.cs` | Win32 / GDI / Shell / WinHTTP / Winsock P/Invoke 封装 |
| `src/Config.cs` | 品种与主题枚举、INI 配置读写、注册表开机自启 |
| `src/GoldDataService.cs` | WinHTTP 多源抓取、容灾切换、24h 折算、URL/私网安全校验 |
| `src/FloatingWindow.cs` | 分层悬浮窗渲染、拖拽吸边、双击切换、托盘图标与原生菜单 |
| `src/Program.cs` | 单实例互斥、DPI 初始化、主消息循环、非重入定时拉取、自检入口 |

## macOS 版本
`mac/` 目录下是 macOS 原生版本（Swift + AppKit，对应 Windows 版「纯 Win32」的思路，无 Electron/WebView，无需 Xcode 工程文件），功能、数据源与安全校验与 Windows 版完全一致。AppKit 只能在 macOS 上编译，请在任意一台 Mac 上执行：

```bash
xcode-select --install   # 仅需命令行工具，无需完整 Xcode
cd mac
bash build.sh            # 生成 GoldTicker.app
open GoldTicker.app
```

详见 [mac/README.md](mac/README.md)。
