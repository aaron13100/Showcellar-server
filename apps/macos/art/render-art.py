#!/usr/bin/env python3
# SlopTank modification notice: added or changed by SlopTank on 2026-12-24.
"""Regenerate the committed macOS art and disk image layout from the SVG sources.

Authoring only: no build or packaging step runs this. Needs macOS, Google Chrome,
ImageMagick, and the ds_store and mac_alias packages (install them in a temporary
virtual environment). Run it again whenever an SVG, an icon position, the app name
or the volume name changes; the layout file records those names.
"""

from __future__ import annotations

import shutil
import subprocess
import tempfile
import threading
from pathlib import Path

from ds_store import DSStore
from mac_alias import Alias

ART = Path(__file__).resolve().parent
CHROME = "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"
VOLUME_NAME = "Showcellar"
# Window size in points (content area) and the title bar Finder adds above it.
WINDOW_WIDTH, WINDOW_HEIGHT, TITLE_BAR = 660, 480, 28
# Icon centers, matching the empty places in dmg-background.svg.
ICON_POSITIONS = {"Showcellar.app": (170, 206), "Applications": (490, 206), "Read Me.txt": (330, 376)}


def run(*command: object) -> None:
    subprocess.run([str(part) for part in command], check=True, timeout=180)


def screenshot(*arguments: str) -> None:
    """Take one headless screenshot. Chrome writes the file but does not always exit, so stop it."""
    command = [CHROME, "--headless=new", "--disable-gpu", "--mute-audio", "--no-first-run", "--use-mock-keychain",
               "--disable-background-networking", "--disable-component-update", "--disable-sync",
               "--hide-scrollbars", "--default-background-color=00000000", "--force-device-scale-factor=1",
               *arguments]
    with subprocess.Popen(command, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, text=True) as chrome:
        deadline = threading.Timer(180, chrome.kill)
        deadline.start()
        try:
            if not any("written to file" in line for line in chrome.stderr):
                raise SystemExit("Chrome stopped without writing the screenshot")
        finally:
            deadline.cancel()
            chrome.kill()


def render(*, source: str, width: int, height: int, output: Path, work: Path) -> None:
    """Rasterize one SVG at an exact pixel size, keeping transparency."""
    page = work / "page.html"
    page.write_text(
        "<!doctype html><style>html,body{margin:0;background:transparent}img{display:block}</style>"
        f'<img src="{(ART / source).as_uri()}" width="{width}" height="{height}">',
        encoding="utf-8",
    )
    shot = work / "shot.png"
    # The window is larger than the image because Chrome enforces a minimum size.
    screenshot(f"--window-size={width + 600},{height + 600}", f"--user-data-dir={work / 'chrome'}",
               f"--screenshot={shot}", page.as_uri())
    run("magick", shot, "-crop", f"{width}x{height}+0+0", "+repage", "-strip", f"PNG32:{output}")
    shot.unlink()


def render_images(work: Path) -> None:
    iconset = work / "AppIcon.iconset"
    iconset.mkdir()
    for points in (16, 32, 128, 256, 512):
        render(source="app-icon.svg", width=points, height=points, output=iconset / f"icon_{points}x{points}.png", work=work)
        render(source="app-icon.svg", width=points * 2, height=points * 2, output=iconset / f"icon_{points}x{points}@2x.png", work=work)
    run("iconutil", "--convert", "icns", "--output", ART / "AppIcon.icns", iconset)
    render(source="menu-bar.svg", width=18, height=18, output=ART / "MenuBarTemplate.png", work=work)
    render(source="menu-bar.svg", width=36, height=36, output=ART / "MenuBarTemplate@2x.png", work=work)
    background, doubled = work / "background.png", work / "background@2x.png"
    render(source="dmg-background.svg", width=660, height=520, output=background, work=work)
    render(source="dmg-background.svg", width=1320, height=1040, output=doubled, work=work)
    run("tiffutil", "-cathidpicheck", background, doubled, "-out", ART / "dmg-background.tiff")


def write_layout(work: Path) -> None:
    """Record the window layout against a writable volume with the shipped volume name."""
    volume = Path("/Volumes") / VOLUME_NAME
    if volume.exists():
        raise SystemExit(f"Eject {volume} first: the layout must be recorded under that exact name")
    image = work / "layout.dmg"
    run("hdiutil", "create", "-size", "20m", "-fs", "HFS+", "-volname", VOLUME_NAME, image)
    run("hdiutil", "attach", "-nobrowse", "-noautoopen", image)
    try:
        (volume / ".background").mkdir()
        background = volume / ".background" / "dmg-background.tiff"
        shutil.copyfile(ART / "dmg-background.tiff", background)
        layout = ART / "dmg-window.dsstore"
        layout.unlink(missing_ok=True)
        with DSStore.open(str(layout), "w+") as store:
            store["."]["vSrn"] = ("long", 1)
            store["."]["bwsp"] = {
                "WindowBounds": f"{{{{200, 120}}, {{{WINDOW_WIDTH}, {WINDOW_HEIGHT + TITLE_BAR}}}}}",
                "SidebarWidth": 180,
                "ShowStatusBar": False, "ShowTabView": False, "ShowToolbar": False, "ShowPathbar": False,
                "ShowSidebar": False, "ContainerShowSidebar": False, "PreviewPaneVisibility": False,
            }
            # Only the alias record: macOS 26.2 and later shows a blank background
            # when the file also carries a pBBk bookmark record.
            store["."]["icvp"] = {
                "viewOptionsVersion": 1, "backgroundType": 2,
                "backgroundImageAlias": Alias.for_file(str(background)).to_bytes(),
                "backgroundColorRed": 1.0, "backgroundColorGreen": 1.0, "backgroundColorBlue": 1.0,
                "gridOffsetX": 0.0, "gridOffsetY": 0.0, "gridSpacing": 100.0, "arrangeBy": "none",
                "showIconPreview": False, "showItemInfo": False, "labelOnBottom": True,
                "textSize": 13.0, "iconSize": 112.0, "scrollPositionX": 0.0, "scrollPositionY": 0.0,
            }
            store["."]["icvl"] = (b"type", b"icnv")
            for name, position in ICON_POSITIONS.items():
                store[name]["Iloc"] = position
    finally:
        run("hdiutil", "detach", volume)


def main() -> None:
    with tempfile.TemporaryDirectory(prefix="sloptank-art-") as temporary:
        work = Path(temporary)
        render_images(work)
        write_layout(work)
    print(f"Art regenerated in {ART}")


if __name__ == "__main__":
    main()
