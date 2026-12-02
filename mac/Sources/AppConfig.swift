import Foundation

enum GoldInstrument: Int, CaseIterable {
    case au9999 = 0     // 上海黄金交易所 黄金9999 (元/克)
    case auTd = 1       // 上海黄金交易所 黄金T+D (元/克)
    case shfeAu = 2     // 上期所 沪金主连 (元/克)
    case xauUsd = 3     // 国际现货 伦敦金 (美元/盎司)
    case xauCnyGram = 4 // 国际现货折算 人民币/克 (24h)
    case comexGc = 5    // COMEX 纽约黄金期货 (美元/盎司)

    var shortLabel: String {
        switch self {
        case .au9999: return "黄金9999"
        case .auTd: return "黄金T+D"
        case .shfeAu: return "沪金主连"
        case .xauUsd: return "伦敦金"
        case .xauCnyGram: return "国际折算"
        case .comexGc: return "COMEX金"
        }
    }

    var compactTag: String {
        switch self {
        case .au9999: return "金99"
        case .auTd: return "T+D"
        case .shfeAu: return "沪金"
        case .xauUsd: return "XAU"
        case .xauCnyGram: return "折算"
        case .comexGc: return "COMEX"
        }
    }

    var unit: String {
        switch self {
        case .xauUsd, .comexGc: return "$/oz"
        default: return "¥/g"
        }
    }

    var currencyPrefix: String {
        switch self {
        case .xauUsd, .comexGc: return "$"
        default: return "¥"
        }
    }

    static func secondary(for primary: GoldInstrument) -> GoldInstrument {
        switch primary {
        case .xauUsd, .comexGc: return .au9999
        default: return .xauUsd
        }
    }
}

enum WidgetTheme: Int, CaseIterable {
    case darkFrost = 0
    case blackGold = 1
    case lightClean = 2
}

final class AppConfig {
    static let showExistingNotification = "com.goldticker.showExisting"
    static let launchAgentLabel = "com.goldticker.widget"

    private let d: UserDefaults

    init() {
        d = UserDefaults.standard
        d.register(defaults: [
            "PrimaryInstrument": 0,
            "CompactMode": false,
            "Theme": 0,
            "RedUpGreenDown": true,
            "Opacity": 0.92,
            "RefreshSeconds": 5,
            "AlwaysOnTop": true,
            "ClickThrough": false,
            "HasSavedPosition": false,
            "WindowX": 0.0,
            "WindowY": 0.0
        ])
    }

    static var appSupportDirectory: URL {
        FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/Application Support/GoldTicker", isDirectory: true)
    }

    var primaryInstrument: GoldInstrument {
        get { GoldInstrument(rawValue: d.integer(forKey: "PrimaryInstrument")) ?? .au9999 }
        set { d.set(newValue.rawValue, forKey: "PrimaryInstrument") }
    }

    var compactMode: Bool {
        get { d.bool(forKey: "CompactMode") }
        set { d.set(newValue, forKey: "CompactMode") }
    }

    var theme: WidgetTheme {
        get { WidgetTheme(rawValue: d.integer(forKey: "Theme")) ?? .darkFrost }
        set { d.set(newValue.rawValue, forKey: "Theme") }
    }

    var redUpGreenDown: Bool {
        get { d.object(forKey: "RedUpGreenDown") as? Bool ?? true }
        set { d.set(newValue, forKey: "RedUpGreenDown") }
    }

    var opacity: Double {
        get {
            let v = d.object(forKey: "Opacity") as? Double ?? 0.92
            if v < 0.45 { return 0.45 }
            if v > 1.0 { return 1.0 }
            return v
        }
        set { d.set(newValue, forKey: "Opacity") }
    }

    var refreshSeconds: Int {
        get {
            let v = d.integer(forKey: "RefreshSeconds")
            return (v == 3 || v == 5 || v == 10 || v == 30) ? v : 5
        }
        set { d.set(newValue, forKey: "RefreshSeconds") }
    }

    var alwaysOnTop: Bool {
        get { d.object(forKey: "AlwaysOnTop") as? Bool ?? true }
        set { d.set(newValue, forKey: "AlwaysOnTop") }
    }

    var clickThrough: Bool {
        get { d.bool(forKey: "ClickThrough") }
        set { d.set(newValue, forKey: "ClickThrough") }
    }

    var hasSavedPosition: Bool {
        get { d.bool(forKey: "HasSavedPosition") }
        set { d.set(newValue, forKey: "HasSavedPosition") }
    }

    var windowX: Double {
        get { d.double(forKey: "WindowX") }
        set { d.set(newValue, forKey: "WindowX") }
    }

    var windowY: Double {
        get { d.double(forKey: "WindowY") }
        set { d.set(newValue, forKey: "WindowY") }
    }

    // MARK: - 开机自启（LaunchAgent，无需代码签名）

    static func launchAgentPlistURL() -> URL {
        FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/LaunchAgents/com.goldticker.widget.plist")
    }

    static func isLoginItemEnabled() -> Bool {
        FileManager.default.fileExists(atPath: launchAgentPlistURL().path)
    }

    @discardableResult
    static func setLoginItem(_ enable: Bool) -> Bool {
        let plistURL = launchAgentPlistURL()
        do {
            if enable {
                let binaryPath = URL(fileURLWithPath: CommandLine.arguments[0]).standardizedFileURL.path
                let dict: [String: Any] = [
                    "Label": launchAgentLabel,
                    "ProgramArguments": [binaryPath],
                    "RunAtLoad": true,
                    "KeepAlive": false
                ]
                let data = try PropertyListSerialization.data(fromPropertyList: dict, format: .xml, options: 0)
                let dir = plistURL.deletingLastPathComponent()
                try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
                try data.write(to: plistURL)
                runLaunchctl(["unload", "-w", plistURL.path])
                runLaunchctl(["load", "-w", plistURL.path])
            } else {
                runLaunchctl(["unload", "-w", plistURL.path])
                try? FileManager.default.removeItem(at: plistURL)
            }
            return true
        } catch {
            return false
        }
    }

    private static func runLaunchctl(_ arguments: [String]) {
        let task = Process()
        task.executableURL = URL(fileURLWithPath: "/bin/launchctl")
        task.arguments = arguments
        try? task.run()
        task.waitUntilExit()
    }
}
