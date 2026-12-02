import Cocoa
import Darwin

// CLI 自检模式（与 Windows 版 --test-fetch 一致），在单实例锁之前执行
if CommandLine.arguments.contains("--test-fetch") {
    exit(runSelfTest())
}

// 单实例保护：对 run.lock 加排它锁；进程退出（含崩溃）时系统自动释放
let appSupport = AppConfig.appSupportDirectory
try? FileManager.default.createDirectory(at: appSupport, withIntermediateDirectories: true)
let lockFd = open(appSupport.appendingPathComponent("run.lock").path, O_RDWR | O_CREAT, 0o644)
if lockFd >= 0 {
    if flock(lockFd, LOCK_EX | LOCK_NB) != 0 {
        // 已有实例在运行：通知其显示悬浮窗后自己退出
        DistributedNotificationCenter.default().postNotificationName(
            Notification.Name(AppConfig.showExistingNotification),
            object: nil,
            deliverImmediately: true)
        exit(0)
    }
}

// 以 accessory 模式运行：无 Dock 图标、不抢占焦点
let app = NSApplication.shared
app.setActivationPolicy(.accessory)
let delegate = AppDelegate()
app.delegate = delegate
app.run()
