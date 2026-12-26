// SlopTank modification notice: added or changed by SlopTank on 2026-12-25, 2026-12-26.
/** PID-scoped native welcome-window actions used by the installed-app smoke. */
ObjC.import("AppKit");
ObjC.import("Foundation");

class WelcomeUIError extends Error {
    constructor(code, message, hint, cause) {
        super(message);
        this.name = "WelcomeUIError";
        this.code = code;
        this.hint = hint;
        if (cause) this.cause = cause;
    }
}

function welcomeError(code, message, hint, cause) {
    throw new WelcomeUIError(code, message, hint, cause);
}

function now() {
    return Date.now(); // allow-direct-time: this IS the clock for the welcome-window script
}

function nativeErrorCode(error) {
    return error.number || error.code || "unknown";
}

function readConfig(configPath) {
    var raw = $.NSString.stringWithContentsOfFileEncodingError(
        configPath, $.NSUTF8StringEncoding, null);
    if (!raw) welcomeError("config_unreadable", "Could not read welcome UI config: " + configPath,
        "Check the config path and read permissions.");
    try {
        return JSON.parse(ObjC.unwrap(raw));
    } catch (error) {
        welcomeError("config_invalid", "Welcome UI config is not valid JSON: " + String(error),
            "Regenerate the config with the installed-app smoke driver.", error);
    }
}

function run(argv) {
    if (!argv || argv.length !== 1) {
        welcomeError("config_argument", "Expected one JSON config path argument.",
            "Invoke welcome-ui.js with the config path as its only argument.");
    }
    var cfg = readConfig(argv[0]);
    var app = $.NSRunningApplication.runningApplicationWithProcessIdentifier(cfg.pid);
    if (!app || ObjC.unwrap(app.isTerminated)) {
        welcomeError("app_missing", "Owned Showcellar PID is not running.",
            "Confirm the launcher process is still running.");
    }
    var actualBundle = ObjC.unwrap(app.bundleURL.path);
    if (actualBundle !== cfg.bundle) {
        welcomeError("bundle_mismatch", "PID bundle mismatch: " + actualBundle,
            "Use the recorded app PID and its copied bundle.");
    }
    var systemEvents = Application("System Events");
    var process = systemEvents.processes.whose({ unixId: cfg.pid })[0];
    if (!process || !process.exists()) {
        welcomeError("process_unavailable", "System Events cannot see the owned PID " + cfg.pid + ".",
            "Inspect the runner's accessibility automation permission.");
    }

    function delayBriefly() { delay(0.2); }
    /**
     * Look repeatedly until something is found or the time is up, then return null. A window or button can
     * close between being listed and being read, so one failed look means "look again". If the last look
     * also failed, nothing is known about the screen and its error is reported instead of "not there".
     */
    function pollFor(seconds, look) {
        var until = now() + seconds * 1000;
        var lastError = null;
        while (now() < until) {
            try {
                var found = look();
                if (found) return found;
                lastError = null;
            } catch (error) {
                lastError = error;
            }
            delayBriefly();
        }
        if (lastError) throw lastError;
        return null;
    }
    function findWindow(title) {
        try {
            var windows = process.windows;
            for (var index = 0; index < windows.length; index++) {
                var candidate = windows[index];
                if (candidate.exists() && candidate.name() === title) return candidate;
            }
        } catch (error) {
            welcomeError("window_enumeration", "Could not enumerate or inspect windows for target PID " +
                cfg.pid + ": " + String(error) + " (code " + nativeErrorCode(error) + ")",
            "Inspect the target app's accessibility window list.", error);
        }
        return null;
    }
    function waitForWindow(title, seconds) {
        var found = pollFor(seconds, function () { return findWindow(title); });
        if (found) return found;
        welcomeError("window_timeout", "Timed out waiting for owned-app window: " + title,
            "Inspect the app log and the runner's accessibility state.");
    }
    function findButton(window, title) {
        try {
            var buttons = window.buttons;
            for (var index = 0; index < buttons.length; index++) {
                var button = buttons[index];
                if (button.exists() && button.name() === title && button.enabled()) return button;
            }
            var descendants = window.entireContents();
            for (var child = 0; child < descendants.length; child++) {
                var descendant = descendants[child];
                if (descendant.exists() && descendant.role() === "AXButton"
                        && descendant.name() === title && descendant.enabled()) return descendant;
            }
        } catch (error) {
            welcomeError("button_enumeration", "Could not enumerate or inspect buttons for target PID " +
                cfg.pid + ": " + String(error) + " (code " + nativeErrorCode(error) + ")",
            "Inspect the target window's accessibility button list.", error);
        }
        return null;
    }
    function waitForButton(window, title, seconds) {
        var found = pollFor(seconds, function () { return findButton(window, title); });
        if (found) return found;
        welcomeError("button_timeout", "Timed out waiting for button: " + title,
            "Inspect the target window's accessibility buttons.");
    }

    function captureChooserFailure(original, phase) {
        var record = { pid: cfg.pid, bundle: cfg.bundle, selectedTarget: cfg.selectedRoot,
            phase: phase, originalError: { message: String(original), code: nativeErrorCode(original) },
            windows: [], limits: { maxDepth: 5, maxNodes: 160, milliseconds: 5000 } };
        function save() {
            var text = $.NSString.alloc.initWithUTF8String(JSON.stringify(record, null, 2));
            if (!text.writeToFileAtomicallyEncodingError(cfg.diagnosticsPath, true, $.NSUTF8StringEncoding, null)) {
                welcomeError("diagnostics_write", "Could not retain chooser diagnostics at " + cfg.diagnosticsPath,
                    "Inspect the owned smoke work directory permissions.");
            }
        }
        function value(element, property) {
            try {
                var observed = element[property]();
                return observed === null || ["string", "number", "boolean"].indexOf(typeof observed) !== -1
                    ? observed : String(observed);
            } catch (error) {
                return { error: String(error), code: nativeErrorCode(error) };
            }
        }
        var nodes = 0;
        var until = now() + record.limits.milliseconds;
        function hierarchy(element, depth) {
            if (depth > record.limits.maxDepth || nodes >= record.limits.maxNodes || now() > until) {
                return { truncated: true };
            }
            nodes++;
            var entry = {};
            ["role", "name", "description", "enabled", "value"].forEach(function (property) {
                entry[property] = value(element, property);
            });
            try {
                var children = element.uiElements();
                entry.children = [];
                for (var index = 0; index < children.length && nodes < record.limits.maxNodes && now() <= until; index++) {
                    entry.children.push(hierarchy(children[index], depth + 1));
                }
            } catch (error) {
                entry.childrenError = { message: String(error), code: nativeErrorCode(error) };
            }
            return entry;
        }
        try {
            save(); // Retain the original error even if an AX query later stalls.
            var windows = process.windows;
            for (var index = 0; index < windows.length && index < 4 && now() <= until; index++) {
                var window = windows[index];
                var observed = { name: value(window, "name"), topLevelButtons: [], descendantButtons: [], sheets: [] };
                record.windows.push(observed);
                try {
                    var buttons = window.buttons;
                    for (var button = 0; button < buttons.length && button < 30; button++) {
                        observed.topLevelButtons.push({ name: value(buttons[button], "name"),
                            enabled: value(buttons[button], "enabled") });
                    }
                    var descendants = window.entireContents();
                    for (var child = 0; child < descendants.length && now() <= until; child++) {
                        if (value(descendants[child], "role") === "AXButton") {
                            observed.descendantButtons.push({ name: value(descendants[child], "name"),
                                enabled: value(descendants[child], "enabled") });
                        }
                    }
                    save(); // Retain flat button observations before the bounded hierarchy.
                    var sheets = window.sheets;
                    for (var sheet = 0; sheet < sheets.length && sheet < 3; sheet++) {
                        observed.sheets.push(hierarchy(sheets[sheet], 0));
                    }
                } catch (error) {
                    observed.windowStateError = { message: String(error), code: nativeErrorCode(error) };
                }
                observed.hierarchy = hierarchy(window, 0);
                save();
            }
            record.nodesCaptured = nodes;
            save();
        } catch (error) {
            console.log("Chooser diagnostics failed without replacing original error: " + String(error));
        }
    }

    var welcomeTitle = "Welcome to Showcellar";
    if (cfg.action.indexOf("inspect-") === 0) {
        inspectGuest(cfg, process, app, systemEvents, pollFor, waitForWindow);
        return;
    }
    if (cfg.action === "assert-no-welcome") {
        if (pollFor(2, function () { return findWindow(welcomeTitle); })) {
            welcomeError("welcome_reappeared", "Welcome window reappeared after profile initialization.",
                "Inspect the profile state and launcher startup path.");
        }
        return;
    }
    if (cfg.action !== "start-default" && cfg.action !== "choose-and-start") {
        welcomeError("unknown_action", "Unknown welcome action: " + cfg.action,
            "Use start-default, choose-and-start, or assert-no-welcome.");
    }
    process.frontmost = true;
    var welcome = waitForWindow(welcomeTitle, 30);
    if (cfg.action === "choose-and-start") {
        if (!cfg.selectedRoot) {
            welcomeError("root_missing", "Alternate data root was not supplied.",
                "Provide the selected data root to the welcome action.");
        }
        var chooserPhase = "before-folder-panel";
        try {
            chooserPhase = "open-folder-panel";
            waitForButton(welcome, "Use another drive...", 10).click();
            var panel = waitForWindow("Choose Server Data Location", 20);
            chooserPhase = "go-to-folder";
            systemEvents.keystroke("g", { using: ["command down", "shift down"] });
            var sheet = null;
            var sheetUntil = now() + 10 * 1000;
            while (now() < sheetUntil) {
                if (panel.sheets.length > 0) { sheet = panel.sheets[0]; break; }
                delayBriefly();
            }
            if (!sheet || !sheet.exists() || sheet.textFields.length === 0) {
                welcomeError("folder_sheet_missing", "Go to Folder sheet did not expose its path field.",
                    "Inspect the folder chooser's accessibility fields.");
            }
            systemEvents.keystroke("a", { using: ["command down"] });
            systemEvents.keystroke(cfg.selectedRoot);
            systemEvents.keyCode(36);
            var navigationUntil = now() + 15 * 1000;
            while (panel.sheets.length > 0 && now() < navigationUntil) delayBriefly();
            if (panel.sheets.length > 0) {
                welcomeError("folder_navigation_timeout", "Go to Folder did not finish navigating to " + cfg.selectedRoot,
                    "Inspect the chooser's path field and any navigation error.");
            }
            chooserPhase = "waiting-for-use-this-folder";
            waitForButton(panel, "Use This Folder", 15).click();
            chooserPhase = "waiting-for-selected-root-display";
            // The welcome remains present behind the modal. Its new location proves the selection completed.
            var shown = [];
            welcome = pollFor(15, function () {
                var candidate = findWindow(welcomeTitle);
                if (!candidate) return null;
                try {
                    shown = candidate.staticTexts().map(function (text) { return String(text.value()); });
                } catch (error) {
                    welcomeError("location_inspection", "Could not inspect the selected data location for PID " +
                        cfg.pid + ": " + String(error) + " (code " + nativeErrorCode(error) + ")",
                    "Inspect the welcome window's accessibility text.", error);
                }
                return shown.some(function (value) { return value.indexOf(cfg.selectedRoot) !== -1; }) ? candidate : null;
            });
            if (!welcome) {
                welcomeError("root_not_displayed", "Welcome window does not display the selected data root " +
                    cfg.selectedRoot + ": " + JSON.stringify(shown),
                "Confirm the folder chooser applied the selected path.");
            }
        } catch (error) {
            captureChooserFailure(error, chooserPhase);
            throw error;
        }
    }
    waitForButton(welcome, "Start Showcellar", 10).click();
}

/** Record visible controls before any activation, only on the disposable runner. */
function inspectGuest(cfg, process, app, events, poll, waitWindow) {
    var env = $.NSProcessInfo.processInfo.environment;
    if (ObjC.unwrap(env.objectForKey("GITHUB_ACTIONS")) !== "true" || ObjC.unwrap(env.objectForKey("RUNNER_OS")) !== "macOS") {
        welcomeError("guest_only", "Native observations require a GitHub macOS guest.", "Run installed-smoke.");
    }
    var folder = cfg.diagnosticsPath.slice(0, cfg.diagnosticsPath.lastIndexOf("/") + 1);
    var observations = { pid: cfg.pid, errors: [] };
    function record(name, observe) {
        try {
            observations[name] = observe();
        } catch (error) {
            observations.errors.push({ step: name, message: String(error), code: nativeErrorCode(error) });
        }
        var text = $.NSString.alloc.initWithUTF8String(JSON.stringify(observations, null, 2));
        if (!text.writeToFileAtomicallyEncodingError(folder + cfg.action + ".json", true, $.NSUTF8StringEncoding, null)) {
            welcomeError("write_failed", "Could not write " + cfg.action, "Check guest output permissions.");
        }
    }
    function screenshot(name) {
        record(name + "-capture", function () {
            var task = $.NSTask.alloc.init;
            task.launchPath = "/usr/sbin/screencapture";
            task.arguments = ["-x", folder + name + ".png"];
            task.launch;
            task.waitUntilExit;
            return task.terminationStatus;
        });
    }
    function controls(target) {
        return target.entireContents().map(function (node) {
            var role = node.role();
            return { role: role, name: node.name(), text: role === "AXStaticText" ? node.value() : null };
        });
    }
    if (cfg.action === "inspect-status") {
        record("status", function () {
            var status = waitWindow("Showcellar", 15);
            screenshot("status");
            return controls(status);
        });
        return;
    }
    var welcome = cfg.action === "inspect-welcome";
    if (welcome) {
        var window = waitWindow("Welcome to Showcellar", 30);
        record("frontmost", function () { return process.frontmost(); });
        screenshot("welcome");
        record("welcome", function () { return controls(window); });
    }
    function showMenu(label) {
        var bars = process.menuBars();
        var icon = bars[bars.length - 1].menuBarItems[0];
        observations.icon = { name: icon.name(), description: icon.description(), position: icon.position() };
        icon.click();
        var menu = poll(5, function () { return icon.menus.length && icon.menus[0]; });
        if (label) screenshot(label);
        return menu.menuItems();
    }
    function inspectMenu(label) {
        record(label, function () {
            var items = showMenu(label);
            var rows = items.map(function (item) { return { title: item.name(), enabled: item.enabled() }; });
            events.keyCode(53);
            return rows;
        });
    }
    inspectMenu(welcome ? "menu-stopped" : "menu-ready");
    if (!welcome) {
        record("appearance", function () { events.appearancePreferences.darkMode = true; return events.appearancePreferences.darkMode(); });
        inspectMenu("menu-dark");
    }
    var helper = cfg.bundle + "/Contents/Helpers/MenuExtension.app";
    var info = $.NSDictionary.dictionaryWithContentsOfFile(helper + "/Contents/Info.plist");
    var manifest = ObjC.deepUnwrap(info);
    if (manifest && manifest.SlopTankMenuItems) {
        var entries = manifest.SlopTankMenuItems;
        entries.forEach(function (entry, index) {
            if (Boolean(entry.needsServer) === !welcome) {
                record("dialog-" + index, function () {
                    return inspectDialog(entry.title, helper, manifest.CFBundleIdentifier, events, poll, showMenu, controls, screenshot);
                });
            }
        });
    }
    if (welcome) {
        app.terminate;
        if (!poll(15, function () { return !process.exists(); })) {
            welcomeError("quit_timeout", "Welcome app did not quit.", "Inspect the guest screen.");
        }
    }
}

/** Exercise only entries declared by the installed bundle and inspect its own helper windows. */
function inspectDialog(title, helper, bundleID, events, poll, showMenu, controls, screenshot) {
    function choose() {
        var item = showMenu().filter(function (row) { return row.name() === title; })[0];
        if (!item || !item.enabled()) welcomeError("missing_item", title, "Inspect menu state.");
        item.click();
    }
    function dialogs() {
        var owners = events.processes.whose({ bundleIdentifier: bundleID })();
        var found = [];
        for (var i = 0; i < owners.length; i++) {
            var owner = owners[i];
            var pid = owner.unixId();
            var candidate = $.NSRunningApplication.runningApplicationWithProcessIdentifier(pid);
            if (ObjC.unwrap(candidate.bundleURL.path) === helper && owner.windows.length) {
                found.push({ pid: pid, owner: owner });
            }
        }
        return found;
    }
    choose();
    var first;
    try {
        first = poll(20, function () { return dialogs()[0]; });
        if (first) delay(1); // Let the alert finish its opening animation before capture.
    } finally {
        screenshot("dialog-" + (first ? first.pid : "missing-" + $.NSProcessInfo.processInfo.processIdentifier));
    }
    if (!first) welcomeError("no_dialog", title, "Inspect helper startup.");
    var result = { title: title, frontmost: first.owner.frontmost(), controls: controls(first.owner.windows[0]) };
    choose();
    var again = poll(20, function () {
        var visible = dialogs();
        return visible.length === 1 && visible[0].pid !== first.pid && visible[0];
    });
    result.oneReplacement = Boolean(again);
    if (again) {
        var win = again.owner.windows[0];
        var addresses = win.entireContents().filter(function (label) {
            return label.role() === "AXStaticText" && /^https?:/.test(label.value());
        });
        if (addresses.length) {
            var address = addresses[0].value();
            function matches() { return ObjC.unwrap($.NSPasteboard.generalPasteboard.stringForType($.NSPasteboardTypeString)) === address; }
            $.NSPasteboard.generalPasteboard.clearContents;
            addresses[0].click();
            if (poll(2, function () { return again.owner.frontmost(); })) {
                events.keystroke("a", { using: ["command down"] });
                events.keystroke("c", { using: ["command down"] });
                result.selectionCopied = Boolean(poll(2, matches));
            }
            $.NSPasteboard.generalPasteboard.clearContents;
            var copy = win.buttons().filter(function (button) { return /^Copy/.test(button.name()); })[0];
            if (copy) {
                copy.click();
                result.buttonCopied = Boolean(poll(5, matches));
            }
        }
    }
    return result;
}
