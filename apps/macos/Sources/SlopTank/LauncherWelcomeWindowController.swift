// Offers the first-run start action and optional pre-start server-data location.
import AppKit

@MainActor
final class LauncherWelcomeWindowController: NSWindowController {
    private let coordinator: LauncherCoordinator
    private let introLabel = NSTextField(wrappingLabelWithString: "Showcellar shows your library in your web browser. When you choose Start Showcellar, a setup page opens where you create your account and pick the folders that hold your movies and shows.\n\nShowcellar then keeps running from the menu bar at the top of the screen. Leave it running while you watch; to come back later, open Showcellar again or use its menu bar icon.")
    private let locationLabel = NSTextField(wrappingLabelWithString: "")
    private let startButton = NSButton(title: "Start Showcellar", target: nil, action: nil)
    private let chooseButton = NSButton(title: "Use another drive...", target: nil, action: nil)

    init(coordinator: LauncherCoordinator) {
        self.coordinator = coordinator
        let window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 500, height: 330),
            styleMask: [.titled, .closable],
            backing: .buffered,
            defer: false
        )
        window.title = "Welcome to Showcellar"
        window.center()
        super.init(window: window)
        configureContents()
        updateLocation(coordinator.dataRootDisplayPath)
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { nil }

    func updateLocation(_ path: String) {
        locationLabel.stringValue = "Server data will be stored here:\n\(path)\n\nShowcellar will not move or delete existing files. This location is fixed after the first successful startup."
        fitToContent()
    }

    private func configureContents() {
        guard let content = window?.contentView else { return }
        let title = NSTextField(labelWithString: "Your private media server")
        title.font = .boldSystemFont(ofSize: 20)
        introLabel.maximumNumberOfLines = 0
        introLabel.lineBreakMode = .byWordWrapping
        introLabel.preferredMaxLayoutWidth = 452
        locationLabel.maximumNumberOfLines = 0
        locationLabel.lineBreakMode = .byWordWrapping
        locationLabel.preferredMaxLayoutWidth = 452
        startButton.target = self
        startButton.action = #selector(start)
        startButton.keyEquivalent = "\r"
        chooseButton.target = self
        chooseButton.action = #selector(chooseLocation)
        window?.setAccessibilityIdentifier("sloptank.welcome.window")
        title.setAccessibilityIdentifier("sloptank.welcome.title")
        introLabel.setAccessibilityIdentifier("sloptank.welcome.intro")
        locationLabel.setAccessibilityIdentifier("sloptank.welcome.location")
        startButton.setAccessibilityIdentifier("sloptank.welcome.start")
        chooseButton.setAccessibilityIdentifier("sloptank.welcome.choose-location")
        [title, introLabel, locationLabel, startButton, chooseButton].forEach {
            $0.translatesAutoresizingMaskIntoConstraints = false
            content.addSubview($0)
        }
        NSLayoutConstraint.activate([
            title.widthAnchor.constraint(equalToConstant: 452),
            title.leadingAnchor.constraint(equalTo: content.leadingAnchor, constant: 24),
            title.trailingAnchor.constraint(equalTo: content.trailingAnchor, constant: -24),
            title.topAnchor.constraint(equalTo: content.topAnchor, constant: 24),
            introLabel.leadingAnchor.constraint(equalTo: title.leadingAnchor),
            introLabel.trailingAnchor.constraint(equalTo: title.trailingAnchor),
            introLabel.topAnchor.constraint(equalTo: title.bottomAnchor, constant: 12),
            locationLabel.leadingAnchor.constraint(equalTo: title.leadingAnchor),
            locationLabel.trailingAnchor.constraint(equalTo: title.trailingAnchor),
            locationLabel.topAnchor.constraint(equalTo: introLabel.bottomAnchor, constant: 14),
            chooseButton.leadingAnchor.constraint(equalTo: title.leadingAnchor),
            chooseButton.topAnchor.constraint(equalTo: locationLabel.bottomAnchor, constant: 18),
            chooseButton.bottomAnchor.constraint(equalTo: content.bottomAnchor, constant: -24),
            startButton.trailingAnchor.constraint(equalTo: title.trailingAnchor),
            startButton.centerYAnchor.constraint(equalTo: chooseButton.centerYAnchor)
        ])
    }

    @objc private func start() {
        window?.orderOut(nil)
        coordinator.start()
    }

    @objc private func chooseLocation() {
        coordinator.chooseDataRoot()
        updateLocation(coordinator.dataRootDisplayPath)
    }
}
