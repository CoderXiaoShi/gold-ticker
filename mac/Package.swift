// swift-tools-version:5.5
import PackageDescription

let package = Package(
    name: "GoldTicker",
    platforms: [
        .macOS(.v11)
    ],
    products: [
        .executable(name: "GoldTicker", targets: ["GoldTicker"])
    ],
    targets: [
        .executableTarget(
            name: "GoldTicker",
            path: "Sources"
        )
    ]
)
