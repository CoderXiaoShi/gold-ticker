import Cocoa

final class PanelController: NSObject, NSMenuDelegate {
    private static let dualSize = NSSize(width: 250, height: 76)
    private static let compactSize = NSSize(width: 204, height: 40)
    private static let snapDistance: CGFloat = 12
    private static let alphaPresets: [Double] = [1.0, 0.92, 0.8, 0.65, 0.5]
    private static let refreshPresets: [Int] = [3, 5, 10, 30]

    private static let timeFormatter: DateFormatter = {
        let f = DateFormatter()
        f.dateFormat = "HH:mm:ss"
        f.locale = Locale(identifier: "en_US_POSIX")
        return f
    }()

    private static let priceFormatter: NumberFormatter = {
        let f = NumberFormatter()
        f.numberStyle = .decimal
        f.minimumFractionDigits = 2
        f.maximumFractionDigits = 2
        f.usesGroupingSeparator = true
        f.locale = Locale(identifier: "en_US_POSIX")
        return f
    }()

    private let config: AppConfig
    private let service: GoldDataService

    private var panel: NSPanel!
    private var widgetView: WidgetView!
    private var visualEffect: NSVisualEffectView!
    private var statusItem: NSStatusItem?

    private var accentBar: NSView!
    private var statusDot: NSView!
    private var titleLabel: NSTextField!
    private var timeLabel: NSTextField!
    private var priceLabel: NSTextField!
    private var badgeLabel: NSTextField!
    private var tagLabel: NSTextField!
    private var dividerView: NSView!
    private var secNameLabel: NSTextField!
    private var secPriceLabel: NSTextField!
    private var secPctLabel: NSTextField!

    private var pollTimer: Timer?
    private var flashTimer: Timer?
    private var snapshot = GoldSnapshot()
    private var isFetching = false
    private var visible = true
    private var hovered = false
    private var flashDirection = 0

    init(config: AppConfig, service: GoldDataService) {
        self.config = config
        self.service = service
        super.init()
    }

    // MARK: - 启动

    func start() {
        makePanel()
        positionPanel()
        render()
        panel.orderFrontRegardless()
        createStatusItem()
        startTimer()
        fetchNow()
    }

    func showPanel() {
        visible = true
        panel.orderFrontRegardless()
    }

    private func currentCardSize() -> NSSize {
        return config.compactMode ? Self.compactSize : Self.dualSize
    }

    private func makePanel() {
        let size = currentCardSize()
        let p = NSPanel(
            contentRect: NSRect(x: 0, y: 0, width: size.width, height: size.height),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false)
        p.title = "GoldTicker 实时金价"
        p.isFloatingPanel = true
        p.level = config.alwaysOnTop ? .statusBar : .normal
        p.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        p.hidesOnDeactivate = false
        p.isOpaque = false
        p.backgroundColor = .clear
        p.hasShadow = true
        p.ignoresMouseEvents = config.clickThrough
        p.alphaValue = CGFloat(config.opacity)
        panel = p

        widgetView = WidgetView(frame: NSRect(origin: .zero, size: size))
        widgetView.controller = self
        widgetView.wantsLayer = true
        widgetView.layer?.cornerRadius = 12
        widgetView.layer?.masksToBounds = true

        visualEffect = NSVisualEffectView(frame: widgetView.bounds)
        visualEffect.autoresizingMask = [.width, .height]
        visualEffect.material = .hudWindow
        visualEffect.blendingMode = .behindWindow
        visualEffect.state = .active
        widgetView.addSubview(visualEffect)

        buildSubviews()
        p.contentView = widgetView
        applyLayout()
    }

    private func makeLabel(font: NSFont, alignment: NSTextAlignment = .left) -> NSTextField {
        let field = NSTextField(labelWithString: "")
        field.font = font
        field.alignment = alignment
        field.usesSingleLineMode = true
        field.lineBreakMode = .byTruncatingTail
        field.cell?.truncatesLastVisibleLine = true
        field.cell?.wraps = false
        return field
    }

    private func buildSubviews() {
        accentBar = NSView(frame: .zero)
        accentBar.wantsLayer = true
        accentBar.layer?.cornerRadius = 1.4

        statusDot = NSView(frame: .zero)
        statusDot.wantsLayer = true

        titleLabel = makeLabel(font: NSFont.systemFont(ofSize: 10.5))
        timeLabel = makeLabel(font: NSFont.systemFont(ofSize: 9), alignment: .right)
        priceLabel = makeLabel(font: NSFont.boldSystemFont(ofSize: 20))
        badgeLabel = makeLabel(font: NSFont.boldSystemFont(ofSize: 11.5), alignment: .center)
        badgeLabel.wantsLayer = true
        badgeLabel.layer?.cornerRadius = 6
        tagLabel = makeLabel(font: NSFont.systemFont(ofSize: 10.5))
        dividerView = NSView(frame: .zero)
        dividerView.wantsLayer = true
        secNameLabel = makeLabel(font: NSFont.systemFont(ofSize: 10.5))
        secPriceLabel = makeLabel(font: NSFont.boldSystemFont(ofSize: 12.5))
        secPctLabel = makeLabel(font: NSFont.boldSystemFont(ofSize: 11.5), alignment: .right)

        let all = [accentBar, statusDot, titleLabel, timeLabel, priceLabel,
                   badgeLabel, tagLabel, dividerView, secNameLabel, secPriceLabel, secPctLabel]
        for v in all {
            widgetView.addSubview(v)
        }
    }

    private func applyLayout() {
        let w = widgetView.bounds.width
        let h = widgetView.bounds.height
        priceLabel.font = config.compactMode
            ? NSFont.boldSystemFont(ofSize: 15.5)
            : NSFont.boldSystemFont(ofSize: 20)

        if config.compactMode {
            statusDot.frame = NSRect(x: 12, y: h / 2 - 3, width: 6, height: 6)
            statusDot.layer?.cornerRadius = 3
            tagLabel.frame = NSRect(x: 21, y: 0, width: 40, height: h)
            priceLabel.frame = NSRect(x: 55, y: 0, width: 92, height: h)
            secPctLabel.frame = NSRect(x: w - 13 - 62, y: 0, width: 62, height: h)

            statusDot.isHidden = false
            tagLabel.isHidden = false
            priceLabel.isHidden = false
            secPctLabel.isHidden = false
            accentBar.isHidden = true
            titleLabel.isHidden = true
            timeLabel.isHidden = true
            badgeLabel.isHidden = true
            dividerView.isHidden = true
            secNameLabel.isHidden = true
            secPriceLabel.isHidden = true
        } else {
            accentBar.frame = NSRect(x: 5, y: 10, width: 3, height: 32)
            statusDot.frame = NSRect(x: 13, y: 10.5, width: 5.8, height: 5.8)
            statusDot.layer?.cornerRadius = 2.9
            titleLabel.frame = NSRect(x: 22.5, y: 6, width: 145, height: 15)
            timeLabel.frame = NSRect(x: 118, y: 6, width: w - 13 - 118, height: 15)
            priceLabel.frame = NSRect(x: 12, y: 20, width: 148, height: 26)
            badgeLabel.frame = NSRect(x: w - 13 - 58, y: 22.5, width: 58, height: 20)
            dividerView.frame = NSRect(x: 13, y: 49, width: w - 26, height: 1)
            secNameLabel.frame = NSRect(x: 13, y: 51, width: 56, height: 19)
            secPriceLabel.frame = NSRect(x: 67, y: 51, width: 96, height: 19)
            secPctLabel.frame = NSRect(x: w - 13 - 66, y: 51, width: 66, height: 19)

            accentBar.isHidden = false
            statusDot.isHidden = false
            titleLabel.isHidden = false
            timeLabel.isHidden = false
            priceLabel.isHidden = false
            badgeLabel.isHidden = false
            dividerView.isHidden = false
            secNameLabel.isHidden = false
            secPriceLabel.isHidden = false
            secPctLabel.isHidden = false
            tagLabel.isHidden = true
        }
    }

    // MARK: - 位置与拖拽

    private func positionPanel() {
        if config.hasSavedPosition {
            let saved = NSPoint(x: CGFloat(config.windowX), y: CGFloat(config.windowY))
            panel.setFrameOrigin(clampIntoScreens(saved))
        } else {
            resetToTopRight()
        }
    }

    private func clampIntoScreens(_ origin: NSPoint) -> NSPoint {
        let frame = NSRect(origin: origin, size: panel.frame.size)
        for s in NSScreen.screens where s.frame.intersects(frame) {
            return origin
        }
        if let vis = (NSScreen.main ?? NSScreen.screens.first)?.visibleFrame {
            return NSPoint(
                x: vis.maxX - panel.frame.width - 18,
                y: vis.maxY - panel.frame.height - 18)
        }
        return origin
    }

    private func resetToTopRight() {
        guard let vis = (NSScreen.main ?? NSScreen.screens.first)?.visibleFrame else { return }
        let o = NSPoint(
            x: vis.maxX - panel.frame.width - 18,
            y: vis.maxY - panel.frame.height - 18)
        panel.setFrameOrigin(o)
        saveWindowPosition()
    }

    private func saveWindowPosition() {
        config.windowX = Double(panel.frame.origin.x)
        config.windowY = Double(panel.frame.origin.y)
        config.hasSavedPosition = true
    }

    private func screenForPoint(_ point: NSPoint) -> NSScreen? {
        for s in NSScreen.screens where NSPointInRect(point, s.frame) {
            return s
        }
        return NSScreen.main ?? NSScreen.screens.first
    }

    private func snappedOrigin(_ origin: NSPoint) -> NSPoint {
        var p = origin
        let size = panel.frame.size
        let center = NSPoint(x: origin.x + size.width / 2, y: origin.y + size.height / 2)
        guard let screen = screenForPoint(center) else { return p }
        let vis = screen.visibleFrame
        if abs(p.x - vis.minX) <= Self.snapDistance {
            p.x = vis.minX
        } else if abs(p.x + size.width - vis.maxX) <= Self.snapDistance {
            p.x = vis.maxX - size.width
        }
        if abs(p.y - vis.minY) <= Self.snapDistance {
            p.y = vis.minY
        } else if abs(p.y + size.height - vis.maxY) <= Self.snapDistance {
            p.y = vis.maxY - size.height
        }
        return p
    }

    // 左键按下：双击切换模式；否则进入手动拖拽循环（靠边自动吸附）
    func handleMouseDown(_ event: NSEvent) {
        if event.clickCount >= 2 {
            toggleCompactMode()
            return
        }
        let startOrigin = panel.frame.origin
        let startMouse = NSEvent.mouseLocation
        var moved = false
        while true {
            guard let next = panel.nextEvent(matching: [.leftMouseDragged, .leftMouseUp]) else { break }
            if next.type == .leftMouseUp { break }
            let mouse = NSEvent.mouseLocation
            let dx = mouse.x - startMouse.x
            let dy = mouse.y - startMouse.y
            if abs(dx) > 3 || abs(dy) > 3 { moved = true }
            if moved {
                let origin = snappedOrigin(NSPoint(x: startOrigin.x + dx, y: startOrigin.y + dy))
                panel.setFrameOrigin(origin)
            }
        }
        if moved {
            saveWindowPosition()
        }
    }

    private func toggleCompactMode() {
        let oldRight = panel.frame.maxX
        let oldCenterX = panel.frame.midX
        let oldCenterY = panel.frame.midY
        config.compactMode.toggle()
        let size = currentCardSize()
        var origin = panel.frame.origin
        if let screen = screenForPoint(NSPoint(x: oldCenterX, y: oldCenterY)) {
            let visMidX = (screen.visibleFrame.minX + screen.visibleFrame.maxX) / 2
            if oldCenterX > visMidX {
                origin.x = oldRight - size.width
            }
        }
        panel.setContentSize(size)
        panel.setFrameOrigin(origin)
        saveWindowPosition()
        applyLayout()
        render()
    }

    func hoverChanged(_ on: Bool) {
        if hovered != on {
            hovered = on
            render()
        }
    }

    // MARK: - 数据刷新

    private func startTimer() {
        pollTimer?.invalidate()
        let t = Timer(timeInterval: TimeInterval(config.refreshSeconds), repeats: true) { [weak self] _ in
            self?.fetchNow()
        }
        t.tolerance = 0.5
        RunLoop.main.add(t, forMode: .common)
        pollTimer = t
    }

    private func fetchNow() {
        guard !isFetching else { return }
        isFetching = true
        service.fetchLatest { [weak self] snap in
            DispatchQueue.main.async {
                guard let self = self else { return }
                self.isFetching = false
                self.applySnapshot(snap)
            }
        }
    }

    private func applySnapshot(_ snap: GoldSnapshot) {
        snapshot = snap
        let primary = snap.quote(config.primaryInstrument)
        if primary.isValid, primary.tickDirection != 0 {
            startFlash(primary.tickDirection)
        } else {
            render()
        }
    }

    private func startFlash(_ dir: Int) {
        flashDirection = dir
        flashTimer?.invalidate()
        let t = Timer(timeInterval: 0.65, repeats: false) { [weak self] _ in
            guard let self = self else { return }
            self.flashDirection = 0
            self.render()
        }
        RunLoop.main.add(t, forMode: .default)
        flashTimer = t
        render()
    }

    // MARK: - 渲染

    private struct Palette {
        let material: NSVisualEffectView.Material
        let priceColor: NSColor
        let subColor: NSColor
        let mutedColor: NSColor
        let accentColor: NSColor
        let dividerColor: NSColor
        let borderColor: NSColor
        let hoverBorderColor: NSColor
        let riseColor: NSColor
        let fallColor: NSColor
    }

    private func palette() -> Palette {
        func c(_ r: Double, _ g: Double, _ b: Double, _ a: Double = 1) -> NSColor {
            return NSColor(srgbRed: CGFloat(r), green: CGFloat(g), blue: CGFloat(b), alpha: CGFloat(a))
        }
        switch config.theme {
        case .darkFrost:
            return Palette(
                material: .hudWindow,
                priceColor: c(0.97, 0.98, 0.99),
                subColor: c(0.80, 0.84, 0.88),
                mutedColor: c(0.66, 0.71, 0.78),
                accentColor: c(0.96, 0.77, 0.32),
                dividerColor: c(1, 1, 1, 0.11),
                borderColor: c(1, 1, 1, 0.20),
                hoverBorderColor: c(0.96, 0.77, 0.32, 0.49),
                riseColor: c(1.0, 0.42, 0.46),
                fallColor: c(0.20, 0.86, 0.60))
        case .blackGold:
            return Palette(
                material: .hudWindow,
                priceColor: c(0.97, 0.84, 0.46),
                subColor: c(0.89, 0.85, 0.75),
                mutedColor: c(0.78, 0.72, 0.60),
                accentColor: c(0.89, 0.74, 0.37),
                dividerColor: c(0.83, 0.69, 0.22, 0.16),
                borderColor: c(0.83, 0.69, 0.22, 0.47),
                hoverBorderColor: c(0.91, 0.78, 0.42, 0.75),
                riseColor: c(1.0, 0.42, 0.46),
                fallColor: c(0.20, 0.86, 0.60))
        case .lightClean:
            return Palette(
                material: .menu,
                priceColor: c(0.06, 0.09, 0.16),
                subColor: c(0.20, 0.26, 0.33),
                mutedColor: c(0.39, 0.45, 0.55),
                accentColor: c(0.72, 0.48, 0.04),
                dividerColor: c(0.06, 0.09, 0.16, 0.11),
                borderColor: c(0.06, 0.09, 0.16, 0.18),
                hoverBorderColor: c(0.71, 0.47, 0.04, 0.60),
                riseColor: c(0.86, 0.15, 0.15),
                fallColor: c(0.02, 0.59, 0.41))
        }
    }

    private func healthColor(_ h: DataHealth) -> NSColor {
        switch h {
        case .live: return NSColor(srgbRed: 45 / 255, green: 212 / 255, blue: 143 / 255, alpha: 1)
        case .fallback: return NSColor(srgbRed: 245 / 255, green: 180 / 255, blue: 56 / 255, alpha: 1)
        case .offline: return NSColor(srgbRed: 244 / 255, green: 63 / 255, blue: 94 / 255, alpha: 1)
        case .connecting: return NSColor(srgbRed: 148 / 255, green: 163 / 255, blue: 184 / 255, alpha: 1)
        }
    }

    private func applyColors(_ pal: Palette) {
        widgetView.layer?.borderColor = (hovered ? pal.hoverBorderColor : pal.borderColor).cgColor
        widgetView.layer?.borderWidth = 1
        visualEffect.material = pal.material
        titleLabel.textColor = pal.mutedColor
        timeLabel.textColor = pal.mutedColor
        tagLabel.textColor = pal.accentColor
        secNameLabel.textColor = pal.mutedColor
        accentBar.layer?.backgroundColor = pal.accentColor.cgColor
        dividerView.layer?.backgroundColor = pal.dividerColor.cgColor
    }

    private func render() {
        let pal = palette()
        applyColors(pal)
        widgetView.layer?.cornerRadius = config.compactMode ? widgetView.bounds.height / 2 : 12

        let primary = snapshot.quote(config.primaryInstrument)
        let secondaryInst = GoldInstrument.secondary(for: config.primaryInstrument)
        let secondary = snapshot.quote(secondaryInst)

        statusDot.layer?.backgroundColor = healthColor(snapshot.health).cgColor

        var priceText = primary.isValid ? formatPrice(config.primaryInstrument, primary.price) : "--.--"
        if primary.isValid, flashDirection != 0 {
            priceText += flashDirection > 0 ? " ▲" : " ▼"
        }
        priceLabel.stringValue = priceText
        priceLabel.textColor = flashDirection != 0 ? directionColor(flashDirection, pal) : pal.priceColor

        let pctText = primary.isValid ? formatPercent(primary.changePercent) : "--"
        let pctColor = primary.isValid ? changeColor(primary.changePercent, pal) : pal.mutedColor

        if config.compactMode {
            tagLabel.stringValue = config.primaryInstrument.compactTag
            secPctLabel.stringValue = pctText
            secPctLabel.textColor = pctColor
        } else {
            titleLabel.stringValue = config.primaryInstrument.shortLabel + " · " + config.primaryInstrument.unit
            timeLabel.stringValue = timeDisplayText()
            badgeLabel.stringValue = pctText
            badgeLabel.textColor = pctColor
            badgeLabel.layer?.backgroundColor = pctColor.withAlphaComponent(0.14).cgColor

            secNameLabel.stringValue = secondaryInst.shortLabel
            secPriceLabel.stringValue = secondary.isValid ? formatPrice(secondaryInst, secondary.price) : "--.--"
            secPriceLabel.textColor = pal.subColor
            secPctLabel.stringValue = secondary.isValid ? formatPercent(secondary.changePercent) : "--"
            secPctLabel.textColor = secondary.isValid ? changeColor(secondary.changePercent, pal) : pal.mutedColor
        }

        statusItem?.button?.toolTip = buildTooltip()
    }

    private func timeDisplayText() -> String {
        var text: String
        switch snapshot.health {
        case .connecting:
            text = "连接中"
        case .offline:
            text = "离线"
        case .live, .fallback:
            text = snapshot.updatedAt == Date.distantPast ? "--:--:--" : Self.timeFormatter.string(from: snapshot.updatedAt)
        }
        if config.clickThrough {
            text = "穿透 · " + text
        }
        return text
    }

    private func changeColor(_ pct: Double, _ pal: Palette) -> NSColor {
        if abs(pct) < 0.0001 { return pal.mutedColor }
        let isUp = pct > 0
        let useRed = config.redUpGreenDown ? isUp : !isUp
        return useRed ? pal.riseColor : pal.fallColor
    }

    private func directionColor(_ dir: Int, _ pal: Palette) -> NSColor {
        let useRed = config.redUpGreenDown ? dir > 0 : dir < 0
        return useRed ? pal.riseColor : pal.fallColor
    }

    private func formatPrice(_ inst: GoldInstrument, _ value: Double) -> String {
        let formatted = Self.priceFormatter.string(from: NSNumber(value: value)) ?? String(format: "%.2f", value)
        return inst.currencyPrefix + formatted
    }

    private func formatPercent(_ pct: Double) -> String {
        if pct > 0.0001 { return String(format: "+%.2f%%", pct) }
        if pct < -0.0001 { return String(format: "%.2f%%", pct) }
        return "0.00%"
    }

    private func buildTooltip() -> String {
        let primary = snapshot.quote(config.primaryInstrument)
        let secondaryInst = GoldInstrument.secondary(for: config.primaryInstrument)
        let secondary = snapshot.quote(secondaryInst)
        guard primary.isValid else {
            return "GoldTicker 实时金价 - 正在加载..."
        }
        var tip = "\(config.primaryInstrument.shortLabel): \(formatPrice(config.primaryInstrument, primary.price)) (\(formatPercent(primary.changePercent)))"
        if secondary.isValid {
            tip += "\n\(secondaryInst.shortLabel): \(formatPrice(secondaryInst, secondary.price)) (\(formatPercent(secondary.changePercent)))"
        }
        return tip
    }

    // MARK: - 状态栏图标与菜单

    private func createStatusItem() {
        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        if let button = item.button {
            let icon = Self.goldStatusIcon()
            icon.isTemplate = false
            button.image = icon
        }
        let menu = NSMenu()
        menu.delegate = self
        item.menu = menu
        statusItem = item
    }

    func menuNeedsUpdate(_ menu: NSMenu) {
        menu.removeAllItems()
        fillMenu(menu)
    }

    func buildMenu() -> NSMenu {
        let menu = NSMenu()
        fillMenu(menu)
        return menu
    }

    private func addMenuItem(_ menu: NSMenu, title: String, action: Selector, checked: Bool? = nil) -> NSMenuItem {
        let item = NSMenuItem(title: title, action: action, keyEquivalent: "")
        item.target = self
        if let checked = checked {
            item.state = checked ? .on : .off
        }
        menu.addItem(item)
        return item
    }

    private func instrumentMenuTitle(_ inst: GoldInstrument) -> String {
        switch inst {
        case .au9999: return "黄金9999 (Au99.99 · ¥/g)"
        case .auTd: return "黄金T+D (Au(T+D) · ¥/g)"
        case .shfeAu: return "沪金主连 (AU · ¥/g)"
        case .xauUsd: return "国际伦敦金 (XAU/USD · $/oz)"
        case .xauCnyGram: return "国际折算金价 (24h · ¥/g)"
        case .comexGc: return "COMEX 黄金期货 ($/oz)"
        }
    }

    private func statusHeader() -> String {
        switch snapshot.health {
        case .connecting:
            return "正在连接实时金价数据源..."
        case .offline:
            let t = snapshot.updatedAt == Date.distantPast ? "--:--:--" : Self.timeFormatter.string(from: snapshot.updatedAt)
            return "离线重试中 · 上次更新 " + t
        case .live, .fallback:
            let src = snapshot.sourceName.isEmpty ? "实时源" : snapshot.sourceName
            let t = snapshot.updatedAt == Date.distantPast ? "--:--:--" : Self.timeFormatter.string(from: snapshot.updatedAt)
            return "数据源: \(src) · 更新 \(t)"
        }
    }

    private func fillMenu(_ menu: NSMenu) {
        menu.autoenablesItems = false

        let header = NSMenuItem(title: statusHeader(), action: nil, keyEquivalent: "")
        header.isEnabled = false
        menu.addItem(header)
        menu.addItem(.separator())

        let instrumentItem = NSMenuItem(title: "显示品种", action: nil, keyEquivalent: "")
        let instrumentMenu = NSMenu()
        for inst in GoldInstrument.allCases {
            let item = NSMenuItem(
                title: instrumentMenuTitle(inst),
                action: #selector(instrumentChanged(_:)),
                keyEquivalent: "")
            item.target = self
            item.tag = inst.rawValue
            item.state = config.primaryInstrument == inst ? .on : .off
            instrumentMenu.addItem(item)
        }
        instrumentItem.submenu = instrumentMenu
        menu.addItem(instrumentItem)

        addMenuItem(menu, title: "双行模式（国内+国际）", action: #selector(modeDualToggled), checked: !config.compactMode)
        addMenuItem(menu, title: "极简胶囊（双击悬浮窗可切换）", action: #selector(modeCompactToggled), checked: config.compactMode)
        menu.addItem(.separator())

        let themeItem = NSMenuItem(title: "外观主题", action: nil, keyEquivalent: "")
        let themeMenu = NSMenu()
        let themeNames = ["深色磨砂", "黑金典雅", "浅色简约"]
        for (i, name) in themeNames.enumerated() {
            let item = NSMenuItem(title: name, action: #selector(themeChanged(_:)), keyEquivalent: "")
            item.target = self
            item.tag = i
            item.state = config.theme.rawValue == i ? .on : .off
            themeMenu.addItem(item)
        }
        themeItem.submenu = themeMenu
        menu.addItem(themeItem)

        let redItem = addMenuItem(menu, title: "红涨绿跌（国内习惯）", action: #selector(colorConventionChanged(_:)), checked: config.redUpGreenDown)
        redItem.tag = 1
        let greenItem = addMenuItem(menu, title: "绿涨红跌（国际习惯）", action: #selector(colorConventionChanged(_:)), checked: !config.redUpGreenDown)
        greenItem.tag = 0

        let opacityItem = NSMenuItem(title: "不透明度", action: nil, keyEquivalent: "")
        let opacityMenu = NSMenu()
        let opacityNames = ["100%（不透明）", "92%（推荐）", "80%", "65%", "50%"]
        for (i, name) in opacityNames.enumerated() {
            let item = NSMenuItem(title: name, action: #selector(opacityChanged(_:)), keyEquivalent: "")
            item.target = self
            item.tag = i
            item.state = config.opacity == Self.alphaPresets[i] ? .on : .off
            opacityMenu.addItem(item)
        }
        opacityItem.submenu = opacityMenu
        menu.addItem(opacityItem)

        let refreshItem = NSMenuItem(title: "刷新频率", action: nil, keyEquivalent: "")
        let refreshMenu = NSMenu()
        let refreshNames = ["每 3 秒", "每 5 秒（默认）", "每 10 秒", "每 30 秒"]
        for (i, name) in refreshNames.enumerated() {
            let item = NSMenuItem(title: name, action: #selector(refreshChanged(_:)), keyEquivalent: "")
            item.target = self
            item.tag = Self.refreshPresets[i]
            item.state = config.refreshSeconds == Self.refreshPresets[i] ? .on : .off
            refreshMenu.addItem(item)
        }
        refreshItem.submenu = refreshMenu
        menu.addItem(refreshItem)

        menu.addItem(.separator())
        addMenuItem(menu, title: "窗口始终置顶", action: #selector(topMostToggled), checked: config.alwaysOnTop)
        addMenuItem(menu, title: "鼠标穿透（可从状态图标关闭）", action: #selector(clickThroughToggled), checked: config.clickThrough)
        addMenuItem(menu, title: "开机自动启动", action: #selector(loginItemToggled), checked: AppConfig.isLoginItemEnabled())
        menu.addItem(.separator())
        addMenuItem(menu, title: "立即刷新行情", action: #selector(refreshNowToggled))
        addMenuItem(menu, title: visible ? "隐藏悬浮窗" : "显示悬浮窗", action: #selector(visibleToggled))
        addMenuItem(menu, title: "重置到右上角", action: #selector(resetPositionToggled))
        menu.addItem(.separator())
        addMenuItem(menu, title: "退出 GoldTicker", action: #selector(exitToggled))
    }

    // MARK: - 菜单动作

    @objc private func instrumentChanged(_ sender: NSMenuItem) {
        if let inst = GoldInstrument(rawValue: sender.tag) {
            config.primaryInstrument = inst
        }
        render()
    }

    @objc private func modeDualToggled() {
        if config.compactMode { toggleCompactMode() }
    }

    @objc private func modeCompactToggled() {
        if !config.compactMode { toggleCompactMode() }
    }

    @objc private func themeChanged(_ sender: NSMenuItem) {
        if let t = WidgetTheme(rawValue: sender.tag) {
            config.theme = t
        }
        render()
    }

    @objc private func colorConventionChanged(_ sender: NSMenuItem) {
        config.redUpGreenDown = sender.tag == 1
        render()
    }

    @objc private func opacityChanged(_ sender: NSMenuItem) {
        if sender.tag >= 0, sender.tag < Self.alphaPresets.count {
            config.opacity = Self.alphaPresets[sender.tag]
            panel.alphaValue = CGFloat(config.opacity)
        }
    }

    @objc private func refreshChanged(_ sender: NSMenuItem) {
        if Self.refreshPresets.contains(sender.tag) {
            config.refreshSeconds = sender.tag
            startTimer()
        }
    }

    @objc private func topMostToggled() {
        config.alwaysOnTop.toggle()
        panel.level = config.alwaysOnTop ? .statusBar : .normal
    }

    @objc private func clickThroughToggled() {
        config.clickThrough.toggle()
        panel.ignoresMouseEvents = config.clickThrough
        render()
    }

    @objc private func loginItemToggled() {
        _ = AppConfig.setLoginItem(!AppConfig.isLoginItemEnabled())
    }

    @objc private func refreshNowToggled() {
        fetchNow()
    }

    @objc private func visibleToggled() {
        visible.toggle()
        if visible {
            panel.orderFrontRegardless()
        } else {
            panel.orderOut(nil)
        }
    }

    @objc private func resetPositionToggled() {
        resetToTopRight()
    }

    @objc private func exitToggled() {
        NSApp.terminate(nil)
    }

    // MARK: - 状态栏金色 Au 图标（代码绘制，无需图片资源）

    static func goldStatusIcon() -> NSImage {
        let pointSize: CGFloat = 18
        let pixels = 36
        let image = NSImage(size: NSSize(width: pointSize, height: pointSize))
        guard let rep = NSBitmapImageRep(
            bitmapDataPlanes: nil,
            pixelsWide: pixels,
            pixelsHigh: pixels,
            bitsPerSample: 8,
            samplesPerPixel: 4,
            hasAlpha: true,
            isPlanar: false,
            colorSpaceName: .deviceRGB,
            bytesPerRow: 0,
            bitsPerPixel: 0) else { return image }
        rep.size = NSSize(width: pointSize, height: pointSize)

        NSGraphicsContext.saveGraphicsState()
        if let context = NSGraphicsContext(bitmapImageRep: rep) {
            NSGraphicsContext.current = context
            let rect = NSRect(x: 1.5, y: 1.5, width: pointSize - 3, height: pointSize - 3)
            NSBezierPath(ovalIn: rect).addClip()
            if let gradient = NSGradient(
                starting: NSColor(srgbRed: 0.984, green: 0.839, blue: 0.384, alpha: 1),
                ending: NSColor(srgbRed: 0.776, green: 0.525, blue: 0.070, alpha: 1)) {
                gradient.draw(in: rect, angle: -45)
            }
            let paragraph = NSMutableParagraphStyle()
            paragraph.alignment = .center
            let attributes: [NSAttributedString.Key: Any] = [
                .font: NSFont.boldSystemFont(ofSize: 9),
                .foregroundColor: NSColor(srgbRed: 0.165, green: 0.110, blue: 0.016, alpha: 1),
                .paragraphStyle: paragraph
            ]
            NSAttributedString(string: "Au", attributes: attributes)
                .draw(in: NSRect(x: 0, y: 3.5, width: pointSize, height: 11))
        }
        NSGraphicsContext.restoreGraphicsState()
        image.addRepresentation(rep)
        return image
    }
}

// MARK: - 悬浮窗内容视图

final class WidgetView: NSView {
    weak var controller: PanelController?

    override var isFlipped: Bool { true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func mouseDown(with event: NSEvent) {
        controller?.handleMouseDown(event)
    }

    override func menu(for event: NSEvent) -> NSMenu? {
        return controller?.buildMenu()
    }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        for ta in trackingAreas {
            removeTrackingArea(ta)
        }
        addTrackingArea(NSTrackingArea(
            rect: bounds,
            options: [.mouseEnteredAndExited, .activeAlways],
            owner: self,
            userInfo: nil))
    }

    override func mouseEntered(with event: NSEvent) {
        controller?.hoverChanged(true)
    }

    override func mouseExited(with event: NSEvent) {
        controller?.hoverChanged(false)
    }
}
