# SlopTank modification notice: added or changed by SlopTank on 2026-12-28.
"""Verify the public Windows installer beside upstream Jellyfin on a disposable runner."""

import argparse
import ctypes
import hashlib
import ipaddress
import json
import os
import shutil
import subprocess
import time
import winreg
import zipfile
from pathlib import Path
from urllib.error import URLError
from urllib.request import ProxyHandler, Request, build_opener

WINDOWS_DIR = Path(__file__).resolve().parent
BROWSER = WINDOWS_DIR.parent / "macos" / "smoke-browser-ui.cjs"
REGISTRY_KEY = r"Software\Showcellar\Server"
UPSTREAM_KEY = r"Software\Jellyfin\Server"
STARTUP_KEY = r"Software\Microsoft\Windows\CurrentVersion\Run"
SERVICE = "ShowcellarServer"
FIREWALL_RULE = "Showcellar Server"
ADMIN = "windows-smoke"
PASSWORD = "OnlyForTheWindowsSmoke"
HTTP = build_opener(ProxyHandler({}))


def command(*args, timeout=120):
    return subprocess.run(args, check=True, timeout=timeout)


def ps(script, timeout=60):
    result = subprocess.run(
        ["powershell.exe", "-NoProfile", "-NonInteractive", "-Command",
         "$ErrorActionPreference = 'Stop'; " + script],
        check=False, timeout=timeout, capture_output=True, text=True,
    )
    if result.returncode:
        raise RuntimeError(f"PowerShell exit {result.returncode} during {script}: {result.stderr.strip()}")
    return result.stdout.strip()


def quote(value):
    return "'" + str(value).replace("'", "''") + "'"


def check(actual, expected, description):
    if actual != expected:
        raise AssertionError(f"{description}: expected {expected!r}, observed {actual!r}")


def eventually(description, observe, predicate=bool, timeout=120):
    deadline = time.monotonic() + timeout
    while True:
        actual = observe()
        if predicate(actual):
            return actual
        if time.monotonic() >= deadline:
            raise AssertionError(f"Timed out waiting for {description}. Last observation: {actual!r}")
        time.sleep(0.5)


def registry(root, path):
    try:
        with winreg.OpenKey(root, path, 0, winreg.KEY_READ | winreg.KEY_WOW64_32KEY) as key:
            return dict(winreg.EnumValue(key, index)[:2] for index in range(winreg.QueryInfoKey(key)[1]))
    except FileNotFoundError:
        return None


def startup():
    return (registry(winreg.HKEY_CURRENT_USER, STARTUP_KEY) or {}).get("ShowcellarTray")


def service(name):
    result = ps(
        f"Get-CimInstance Win32_Service -Filter \"Name = '{name}'\" | "
        "Select-Object Name, StartMode, State, StartName, ProcessId, PathName | ConvertTo-Json -Compress"
    )
    return json.loads(result) if result else None


def processes(executable):
    result = ps(
        f"$matches = @(Get-CimInstance Win32_Process -Filter \"Name = '{executable.name}'\" | "
        f"Where-Object ExecutablePath -eq {quote(executable)} | "
        "ForEach-Object ProcessId); ConvertTo-Json -InputObject $matches -Compress"
    )
    return json.loads(result)


def http_json(base_url, path, payload=None, headers=None):
    data = json.dumps(payload).encode() if payload is not None else None
    request = Request(base_url + path, data=data, headers=headers or {})
    with HTTP.open(request, timeout=4) as response:
        return json.load(response)


def health(base_url):
    try:
        with HTTP.open(base_url + "/health", timeout=3) as response:
            return f"HTTP {response.status}"
    except (URLError, TimeoutError, ConnectionError) as error:
        return str(error)


def compare_file(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def upstream_snapshot(install_path, config_path, service_name):
    snapshot = service(service_name)
    check(snapshot["State"], "Running", "upstream Jellyfin service state")
    check(health("http://127.0.0.1:8096"), "HTTP 200", "upstream Jellyfin owns 8096")
    files = sorted(path for path in config_path.rglob("*") if path.suffix in {".xml", ".json"})
    if not files:
        raise AssertionError(f"Upstream Jellyfin did not write configuration under {config_path}")
    executable = install_path / "jellyfin.exe"
    pids = processes(executable)
    if len(pids) != 1:
        raise AssertionError(f"Expected one upstream server at {executable}, observed PIDs {pids}")
    return {
        "serverId": http_json("http://127.0.0.1:8096", "/System/Info/Public")["Id"],
        "registry": registry(winreg.HKEY_LOCAL_MACHINE, UPSTREAM_KEY),
        "service": snapshot,
        "serverPids": pids,
        "programSha256": compare_file(executable),
        "programFiles": {str(path.relative_to(install_path)): path.stat().st_size
                         for path in sorted(install_path.rglob("*")) if path.is_file()},
        "configurationSha256": {str(path.relative_to(config_path)): compare_file(path) for path in files},
    }


def firewall_rule():
    raw = ps(
        f"$rule = @(Get-NetFirewallRule | Where-Object DisplayName -eq '{FIREWALL_RULE}'); "
        "ConvertTo-Json -Compress -Depth 3 -InputObject @($rule | ForEach-Object { "
        "$app = $_ | Get-NetFirewallApplicationFilter; "
        "$address = $_ | Get-NetFirewallAddressFilter; "
        "@{ profile = [string]$_.Profile; enabled = [string]$_.Enabled; "
        "direction = [string]$_.Direction; action = [string]$_.Action; "
        "program = $app.Program; remoteAddress = @($address.RemoteAddress) } })"
    )
    return json.loads(raw)


def lan_address():
    return json.loads(ps(
        "$if = Get-NetIPConfiguration | Where-Object IPv4DefaultGateway | Select-Object -First 1; "
        "@{ ip = $if.IPv4Address[0].IPAddress; prefix = $if.IPv4Address[0].PrefixLength; "
        "gateway = $if.IPv4DefaultGateway[0].NextHop } | ConvertTo-Json -Compress"
    ))


def allowed_remote(addresses, peer, local_network):
    for address in addresses:
        if address == "Any":
            return True
        if address in ("LocalSubnet", "LocalSubnet4") and peer in local_network:
            return True
        if address[0].isdigit() and peer in ipaddress.ip_network(address, strict=False):
            return True
    return False


def verify_firewall(exe, base_url):
    rules = firewall_rule()
    check(len(rules), 1, f"installed firewall rules {rules}")
    rule = rules[0]
    check(set(rule["profile"].split(", ")), {"Private", "Domain"}, "allowed firewall profiles")
    check((rule["enabled"], rule["direction"], rule["action"]), ("True", "Inbound", "Allow"),
          "inbound firewall rule")
    check(Path(os.path.expandvars(rule["program"])), exe, "firewall application")
    network = lan_address()
    peer = ipaddress.ip_address(network["gateway"])
    subnet = ipaddress.ip_network(f'{network["ip"]}/{network["prefix"]}', strict=False)
    if not allowed_remote(rule["remoteAddress"], peer, subnet):
        raise AssertionError(f"The firewall rule {rule} does not allow peer address {peer}")
    lan_url = base_url.replace("127.0.0.1", network["ip"])
    check(health(lan_url), "HTTP 200", f"server reachable at its non-loopback URL {lan_url}")
    return {"rule": rule, "peerAddressAllowedByRule": str(peer), "lanUrl": lan_url}


def tray(action, evidence):
    command(
        "powershell.exe", "-NoProfile", "-NonInteractive", "-File", WINDOWS_DIR / "smoke-tray.ps1",
        "-Action", action, "-Evidence", evidence,
        timeout=120,
    )


def install(installer, mode):
    command(installer, "/S", f"/MODE={mode}", timeout=300)
    entries = registry(winreg.HKEY_LOCAL_MACHINE, REGISTRY_KEY)
    check((entries or {}).get("Mode"), mode, f"installed registry values {entries}")


def uninstall(program, data):
    uninstallers = list(program.glob("*ninstall*.exe"))
    check(len(uninstallers), 1, f"uninstaller executables in {program}: {uninstallers}")
    command(uninstallers[0], "/S", timeout=180)
    eventually("installation removal and uninstaller finish", program.exists, lambda exists: not exists)
    check(registry(winreg.HKEY_LOCAL_MACHINE, REGISTRY_KEY), None, "installer registry removal")
    app_key = rf"Software\Microsoft\Windows\CurrentVersion\Uninstall\{SERVICE}"
    check(registry(winreg.HKEY_LOCAL_MACHINE, app_key), None, "Windows Installed apps registration removal")
    check(startup(), None, "tray startup entry removal")
    check(service(SERVICE), None, "service removal")
    check(firewall_rule(), [], "firewall rule removal")
    check(data.is_dir(), True, "silent uninstall retains the user's data by default")


def make_browser_config(work, ffmpeg, base_url):
    media_dir = work / "media"
    media_dir.mkdir()
    command("icacls.exe", media_dir, "/grant", "*S-1-5-20:(OI)(CI)(RX)")
    media = media_dir / "Windows Smoke Clip.mp4"
    command(
        ffmpeg, "-nostdin", "-hide_banner", "-loglevel", "error",
        "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=24",
        "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo", "-t", "24",
        "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac",
        "-movflags", "+faststart", media,
    )
    media.with_suffix(".nfo").write_text(
        "<movie><title>Windows Smoke Clip</title><lockdata>true</lockdata></movie>", encoding="utf-8"
    )
    config_path = work / "browser-config.json"
    config_path.write_text(json.dumps({
        "baseUrl": base_url, "mediaDirectory": str(media_dir), "mediaName": media.name,
        "mediaPath": str(media), "libraryName": "Windows Smoke Library",
        "adminName": ADMIN, "adminPassword": PASSWORD, "workDir": str(work), "checkFfmpegHealth": True,
    }), encoding="utf-8")
    return config_path


def browser_setup(work, ffmpeg, base_url):
    work.mkdir()
    config = make_browser_config(work, ffmpeg, base_url)
    command("node", BROWSER, config, timeout=600)
    result = json.loads((work / "browser-journey.json").read_text(encoding="utf-8"))
    check(result["status"], "passed", f"browser journey {work}")
    check(result["playback"]["advanced"], True, "actual browser video playback")
    return result


def verify_upgraded_library(base_url, original):
    client = 'MediaBrowser Client="Installer smoke", Device="CI", DeviceId="installer-smoke", Version="1.0"'
    credentials = {"Username": ADMIN, "Pw": PASSWORD}
    session = http_json(base_url, "/Users/AuthenticateByName", credentials, {
        "Content-Type": "application/json", "Authorization": client,
    })
    user_id = session["User"]["Id"]
    check(user_id, original["adminUserId"], "administrator preserved across upgrade")
    token = session["AccessToken"]
    headers = {"Authorization": f'{client}, Token="{token}"'}
    item_id = original["itemId"]
    item = http_json(base_url, f"/Items/{item_id}?userId={user_id}", headers=headers)
    check(item["Id"], item_id, "library item preserved across upgrade")
    request = Request(f"{base_url}/Videos/{item_id}/stream.mp4?static=true",
                      headers={**headers, "Range": "bytes=0-31"})
    with HTTP.open(request, timeout=10) as response:
        check(response.status, 206, "retained clip serves a playable byte range")
        check(response.read(32)[4:8], b"ftyp", "retained clip returns MP4 bytes")
    return {"adminUserId": user_id, "itemId": item_id, "rangeStatus": 206}


def assert_fresh(program, data):
    check(program.exists(), False, f"pre-existing program at {program}")
    check(data.exists(), False, f"pre-existing data at {data}")
    check(registry(winreg.HKEY_LOCAL_MACHINE, REGISTRY_KEY), None, "pre-existing installer registry")
    check(registry(winreg.HKEY_LOCAL_MACHINE, UPSTREAM_KEY), None, "pre-existing upstream registry")
    check(service(SERVICE), None, "pre-existing Showcellar service")
    check(service("JellyfinServer"), None, "pre-existing upstream service")
    check(startup(), None, "pre-existing tray startup entry")
    check(firewall_rule(), [], "pre-existing Showcellar firewall rule")


def verify_argument_rejections(installer, work, program, data):
    override = work / "refused-path"
    rejected = {}
    for arg in (f"/D={override}", "/D=", "/MODE=Invalid"):
        attempt = subprocess.run([installer, "/S", arg], check=False, timeout=60)
        if attempt.returncode == 0:
            raise AssertionError(f"Installer accepted invalid argument {arg!r}")
        assert_fresh(program, data)
        check(override.exists(), False, "rejected installer command creates no override directory")
        rejected[arg] = attempt.returncode
    return rejected


def install_upstream(installer):
    command(installer, "/S", timeout=300)
    name = "JellyfinServer"
    current = service(name)
    if current and current["State"] == "Stopped":
        ps(f"Start-Service -Name {name}", timeout=90)
    eventually("upstream Jellyfin ready on 8096", lambda: health("http://127.0.0.1:8096"),
               lambda result: result == "HTTP 200")
    entries = registry(winreg.HKEY_LOCAL_MACHINE, UPSTREAM_KEY)
    if not entries:
        raise AssertionError("Upstream installer did not register its 32-bit Jellyfin install")
    program = Path(os.path.expandvars(entries["InstallFolder"]))
    config = Path(os.path.expandvars(entries["DataFolder"])) / "config"
    eventually("upstream Jellyfin configuration", lambda: list(config.glob("*.xml")), timeout=60)
    return lambda: upstream_snapshot(program, config, name)


def wait_ready(exe, base_url):
    eventually(f"Showcellar server process at {exe}", lambda: processes(exe))
    eventually(f"Showcellar ready at {base_url}", lambda: health(base_url),
               lambda result: result == "HTTP 200", timeout=180)


def wait_stopped(exe, base_url):
    eventually(f"Showcellar process to exit at {exe}", lambda: processes(exe),
               lambda pids: not pids)
    check(health(base_url) == "HTTP 200", False, f"Showcellar no longer answers at {base_url}")


def setup_calls(data, minimum):
    receipt = data / "smoke-setup.tsv"
    return eventually(
        f"{minimum} setup helper calls in {receipt}",
        lambda: [line.split("\t") for line in receipt.read_text(encoding="utf-8").splitlines()]
        if receipt.is_file() else [],
        lambda rows: len(rows) >= minimum,
    )


def exercise_addons(data, program, base_url, work, record):
    server = program / "jellyfin.exe"
    initial = setup_calls(data, 1)
    check(initial[0][0], "before", "first fixture call phase")
    check(initial[0][-2], "3", "first setup refusal exit")
    check((service(SERVICE)["StartMode"], service(SERVICE)["State"]), ("Manual", "Stopped"),
          "refused first run retains stopped manual service")
    wait_stopped(server, base_url)
    record("setup-refused", {"calls": initial, "service": service(SERVICE)})

    tray("Start", work / "retry-after-refusal.png")
    second = setup_calls(data, 2)
    check(second[1][0], "before", "setup retried before starting")
    check(second[1][-2], "23", "non-3 setup error exit")
    tray("Dismiss setup error", work / "setup-error.png")
    check((service(SERVICE)["StartMode"], service(SERVICE)["State"]), ("Manual", "Stopped"),
          "failed first run retains stopped manual service")
    wait_stopped(server, base_url)
    record("setup-error", {"calls": second, "service": service(SERVICE)})

    tray("Start", work / "retry-after-error.png")
    wait_ready(server, base_url)
    calls = setup_calls(data, 4)
    check([row[0] for row in calls], ["before", "before", "before", "after"], "first-run helper order")
    check([row[-2] for row in calls], ["3", "23", "0", "0"], "first-run helper exit sequence")
    for row in calls:
        check(row[1:7:2], ["--data", "--config", "--cache"], "first-run helper flags")
        check(Path(row[2]), data, "first-run helper data folder")
        for value in row[2:7:2]:
            if not Path(value).is_dir():
                raise AssertionError(f"First-run helper was given a missing folder: {value}, args {row}")
        check(row[-1], "1", "first-run helper receives launcher lifetime setting")
    tray("Smoke command", work / "addon-command.png")
    tray("Smoke library URL", work / "addon-library.png")
    menu_receipt = data / "smoke-menu.tsv"
    menu = eventually(
        "initial and interactive menu-helper calls",
        lambda: menu_receipt.read_text(encoding="utf-8").splitlines() if menu_receipt.is_file() else [],
        lambda rows: len(rows) >= 3,
    )
    check([line.split("\t")[:-2] for line in menu],
          [["<no arguments>"], ["smoke command with spaces"], ["smoke-library", base_url + "/web/index.html"]],
          "public menu helper receives exactly the contract arguments")
    record("setup-retry-and-menu", {"setup": calls, "menu": menu})


def basic_journey(args, program, data, base_url, record):
    work = args.work_dir / "basic"
    server = program / "jellyfin.exe"
    install(args.installer, "Basic")
    wait_ready(server, base_url)
    eventually("Basic tray startup registration", startup)
    check(service(SERVICE), None, "Basic must run without a Windows service")
    original = browser_setup(work, program / "ffmpeg" / "ffmpeg.exe", base_url)
    media = Path(original["mediaPath"])
    media_digest = compare_file(media)
    record("basic-browser-and-network", {"browser": original, **verify_firewall(server, base_url)})

    tray("Stop", work / "tray-stop.png")
    wait_stopped(server, base_url)
    eventually(
        "Basic graceful stdin shutdown log",
        lambda: any("Launcher standard input was closed, stopping the server" in
                    path.read_text(encoding="utf-8", errors="replace")
                    for path in data.rglob("*.log")),
    )
    record("basic-tray-stop", {"serverPids": processes(server), "health": health(base_url)})
    tray("Start with Windows", work / "tray-startup-off.png")
    eventually("tray startup preference disabled", startup, lambda value: value is None)
    tray("Start", work / "tray-start.png")
    wait_ready(server, base_url)

    before_upgrade = processes(server)
    install(args.installer, "Basic")
    wait_ready(server, base_url)
    after_upgrade = processes(server)
    check(set(before_upgrade).intersection(after_upgrade), set(), "Basic upgrade replaced the running server")
    check(startup(), None, "Basic upgrade did not turn startup back on")
    record("basic-upgrade", {"previousPids": before_upgrade, "currentPids": after_upgrade,
                             **verify_upgraded_library(base_url, original)})
    # Present positive controls immediately before verifying their removal.
    tray("Start with Windows", work / "tray-startup-on.png")
    eventually("tray startup preference enabled", startup)
    verify_firewall(server, base_url)
    uninstall(program, data)
    check(compare_file(media), media_digest, "Basic uninstall keeps external media")
    check((data / "data" / "jellyfin.db").is_file(), True, "Basic uninstall keeps server database")
    record("basic-uninstall", {"dataRetained": str(data), "mediaSha256": media_digest})
    shutil.move(data, work / "retained-data")


def service_journey(args, program, data, base_url, record):
    work = args.work_dir / "service"
    addon_work = args.work_dir / "stand-in"
    addon_work.mkdir()
    server, launcher = program / "jellyfin.exe", program / "ShowcellarTray.exe"
    install(args.fixture_installer, "Service")
    exercise_addons(data, program, base_url, addon_work, record)
    info = eventually("service switches to Automatic", lambda: service(SERVICE),
                      lambda current: current and current["StartMode"] == "Auto")
    check(info["State"], "Running", "service mode is running")
    check(info["StartName"].replace(" ", "").casefold(), r"ntauthority\networkservice", "service account")
    check(startup(), None, "Service does not add a per-user startup entry")
    original = browser_setup(work, program / "ffmpeg" / "ffmpeg.exe", base_url)
    media = Path(original["mediaPath"])
    media_digest = compare_file(media)
    record("service-browser-and-network", {"browser": original, "service": info,
                                            **verify_firewall(server, base_url)})

    tray("Stop", work / "tray-stop.png")
    wait_stopped(server, base_url)
    info = service(SERVICE)
    check((info["StartMode"], info["State"]), ("Auto", "Stopped"), "tray stopped the service")
    tray("Start", work / "tray-start.png")
    wait_ready(server, base_url)
    calls = setup_calls(data, 5)
    check([row[0] for row in calls], ["before", "before", "before", "after", "after"],
          "restart runs the post-readiness helper without repeating first setup")
    record("service-tray-stop-and-restart", {"stoppedService": info, "setup": calls})

    before_upgrade = processes(server)
    install(args.installer, "Service")
    wait_ready(server, base_url)
    after_upgrade = processes(server)
    check(set(before_upgrade).intersection(after_upgrade), set(), "service upgrade replaced the running server")
    info = service(SERVICE)
    check((info["StartMode"], info["State"]), ("Auto", "Running"), "running service survives upgrade")
    check(processes(launcher), [], "service upgrade leaves no tray")
    record("service-running-upgrade", {"service": info, **verify_upgraded_library(base_url, original)})

    ps(f"Stop-Service -Name {SERVICE}", timeout=120)
    wait_stopped(server, base_url)
    for start_mode in ("Manual", "Disabled"):
        ps(f"Set-Service -Name {SERVICE} -StartupType {start_mode}")
        install(args.installer, "Service")
        info = service(SERVICE)
        check((info["StartMode"], info["State"]), (start_mode, "Stopped"),
              f"upgrade restores previously stopped {start_mode} service")
        check(processes(launcher), [], f"{start_mode} service upgrade leaves no tray")
        wait_stopped(server, base_url)
        record(f"service-{start_mode.lower()}-upgrade", info)

    uninstall(program, data)
    check(compare_file(media), media_digest, "Service uninstall keeps external media")
    check((data / "data" / "jellyfin.db").is_file(), True, "Service uninstall keeps server database")
    record("service-uninstall", {"dataRetained": str(data), "mediaSha256": media_digest})


def portable_journey(archive, work, base_url, record):
    work.mkdir()
    with zipfile.ZipFile(archive) as package:
        package.extractall(work / "portable")
    servers = list((work / "portable").rglob("jellyfin.exe"))
    check(len(servers), 1, f"portable server binaries: {servers}")
    server = servers[0]
    web = server.parent / "jellyfin-web"
    ffmpeg = server.parent / "ffmpeg" / "ffmpeg.exe"
    for path in (web / "index.html", ffmpeg):
        check(path.is_file(), True, f"portable payload {path}")
    sqlite = ctypes.CDLL(str(server.parent / "e_sqlite3.dll"))
    sqlite.sqlite3_compileoption_get.argtypes = [ctypes.c_int]
    sqlite.sqlite3_compileoption_get.restype = ctypes.c_char_p
    sqlite.sqlite3_sourceid.restype = ctypes.c_char_p
    sqlite_options = []
    while option := sqlite.sqlite3_compileoption_get(len(sqlite_options)):
        sqlite_options.append(option.decode("ascii"))
    published_options = (server.parent / "sqlite-build-options.txt").read_text(encoding="ascii").splitlines()
    check(sqlite_options, published_options, "matching Windows SQLite build options")
    provenance = json.loads((server.parent / "sources.json").read_text(encoding="utf-8"))
    sqlite_source = next(item for item in provenance["managedSourceArchives"] if item["name"] == "SQLite")
    check(sqlite.sqlite3_sourceid().decode("ascii"), sqlite_source["sourceId"], "matching Windows SQLite source ID")
    record("portable-sqlite-provenance", {"options": sqlite_options, "sourceId": sqlite_source["sourceId"]})
    for path in ("ShowcellarTray.exe", "nssm.exe", "setup.exe", "menu.exe", "Uninstall.exe"):
        check(list((work / "portable").rglob(path)), [], f"portable ZIP excludes {path}")
    config = work / "data" / "config"
    config.mkdir(parents=True)
    config.joinpath("network.xml").write_text(
        '<?xml version="1.0" encoding="utf-8"?>\n'
        "<NetworkConfiguration><InternalHttpPort>8097</InternalHttpPort></NetworkConfiguration>",
        encoding="utf-8",
    )
    with (work / "server.log").open("wb") as stream:
        process = subprocess.Popen(
            [server, "--datadir", work / "data", "--webdir", web, "--ffmpeg", ffmpeg],
            cwd=server.parent, env={**runner_environment(), "SLOPTANK_EXIT_WITH_PARENT": "1"},
            stdin=subprocess.PIPE, stdout=stream, stderr=subprocess.STDOUT,
            creationflags=subprocess.CREATE_NO_WINDOW,
        )
        try:
            wait_ready(server, base_url)
            with HTTP.open(base_url + "/web/index.html", timeout=10) as response:
                check(response.status, 200, "portable ZIP serves its packaged web client")
            process.stdin.close()
            check(process.wait(timeout=120), 0, "portable server stops cleanly")
        finally:
            if process.poll() is None:
                process.kill()
                process.wait(timeout=30)
    check(service(SERVICE), None, "portable launch creates no service")
    check(firewall_rule(), [], "portable launch creates no firewall rule")
    check(startup(), None, "portable launch creates no startup entry")
    record("portable-server", {"server": str(server), "webStatus": 200, "exit": process.returncode})


def runner_environment():
    # allow-direct-env: the Windows smoke entry point reads runner config and passes it to its child.
    return os.environ.copy()


def main():
    environment = runner_environment()
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("installer", "fixture-installer", "zip", "jellyfin-installer", "work-dir"):
        parser.add_argument(f"--{name}", type=Path, required=True)
    args = parser.parse_args()
    for name in ("installer", "fixture_installer", "zip", "jellyfin_installer", "work_dir"):
        setattr(args, name, getattr(args, name).resolve())

    if environment.get("GITHUB_ACTIONS") != "true" or not ctypes.windll.shell32.IsUserAnAdmin():
        raise RuntimeError("Run this installer test as administrator on a disposable GitHub Windows runner.")
    args.work_dir.mkdir()

    # Python uppercases Windows environment keys before copying them into this dict.
    program = Path(environment["PROGRAMFILES"]) / "Showcellar" / "Server"
    data = Path(environment["PROGRAMDATA"]) / "Showcellar" / "Server"
    base_url = "http://127.0.0.1:8097"
    results = []
    stage = "preflight"
    with (args.work_dir / "installer-journey.json").open("w+", encoding="utf-8") as report:
        def record(name, observed, status="passed"):
            results.append({"name": name, "status": status, "observed": observed})
            report.seek(0)
            json.dump(results, report, indent=2)
            report.truncate()
            report.flush()
            print(f"{status}: {name}", flush=True)

        try:
            assert_fresh(program, data)
            record("argument-rejections", verify_argument_rejections(args.installer, args.work_dir, program, data))
            upstream_observation = install_upstream(args.jellyfin_installer)
            upstream = upstream_observation()
            record("upstream-baseline", upstream)

            stage = "basic"
            basic_journey(args, program, data, base_url, record)
            check(upstream_observation(), upstream, "upstream Jellyfin unchanged after Basic")

            stage = "service"
            service_journey(args, program, data, base_url, record)
            check(upstream_observation(), upstream, "upstream Jellyfin unchanged after Service")

            stage = "portable"
            portable_journey(args.zip, args.work_dir / "zip", base_url, record)
            after = upstream_observation()
            check(after, upstream, "upstream Jellyfin unchanged after portable ZIP")
            record("upstream-unchanged", after)
        except Exception as error:
            record(stage, str(error), "failed")
            raise


if __name__ == "__main__":
    main()
