import Cocoa

final class AppDelegate: NSObject, NSApplicationDelegate {
    private var controller: PanelController?

    func applicationDidFinishLaunching(_ notification: Notification) {
        let config = AppConfig()
        let service = GoldDataService()
        let c = PanelController(config: config, service: service)
        controller = c
        c.start()

        DistributedNotificationCenter.default().addObserver(
            self,
            selector: #selector(showExisting),
            name: Notification.Name(AppConfig.showExistingNotification),
            object: nil)
    }

    @objc private func showExisting() {
        controller?.showPanel()
    }
}
