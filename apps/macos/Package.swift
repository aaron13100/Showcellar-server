// swift-tools-version: 5.7
// Defines the dependency-free macOS launcher source package.
import PackageDescription

let package = Package(
    name: "Showcellar",
    platforms: [.macOS(.v12)],
    products: [
        .executable(name: "Showcellar", targets: ["Showcellar"])
    ],
    targets: [
        .executableTarget(name: "Showcellar")
    ]
)
