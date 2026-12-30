#!/usr/bin/env python3
# SlopTank modification notice: added or changed by SlopTank on 2026-11-04, 2026-11-05, 2026-11-15, 2026-12-27, 2026-12-30.
"""Fetch pinned public native components, retaining hashes and upstream materials."""

from __future__ import annotations

import argparse
import hashlib
import json
import shutil
import subprocess
import tarfile
import tempfile
import urllib.request
from pathlib import Path


INTRO_VERSION = "12.0.8.0"
INTRO_COMMIT = "721697ae88f961200e5afee31204c35296957102"
INTRO_SHA256 = "8a4a167df5f8b1579b306c283611838c68313e306ef785603fa9c87e1a905261"


def download(url: str, destination: Path, digest: str) -> None:
    """Download a pinned archive and reject any unexpected payload before extraction."""
    with urllib.request.urlopen(url, timeout=120) as response, destination.open("xb") as output:
        shutil.copyfileobj(response, output)
    actual = hashlib.sha256(destination.read_bytes()).hexdigest()
    if actual != digest:
        raise ValueError(f"component_hash_mismatch: {url}: expected {digest}, received {actual}")


def build_intro_skipper(archive: Path, plugin: Path) -> None:
    """Build the stable source against the host ABI. The release DLL requires Jellyfin 12.4."""
    with tempfile.TemporaryDirectory() as work:
        # macOS reaches its temp folder through a symlink. The compiler reports resolved paths, and
        # upstream's .editorconfig only applies when the project path matches them.
        base = Path(work).resolve()
        with tarfile.open(archive, "r:gz") as source:
            source.extractall(base, filter="data")
        root = base / f"intro-skipper-{INTRO_COMMIT}"
        project = root / "IntroSkipper/IntroSkipper.csproj"
        references = project.read_text(encoding="utf-8")
        references = references.replace('Jellyfin.Controller" Version="12.4.0"', 'Jellyfin.Controller" Version="12.0.0"')
        references = references.replace('Jellyfin.Model" Version="12.4.0"', 'Jellyfin.Model" Version="12.0.0"')
        references = references.replace('UTF.Unknown" Version="2.7.0"', 'UTF.Unknown" Version="2.6.0"')
        project.write_text(references, encoding="utf-8")

        # Upstream sets the release version at build time and embeds its pnpm-built dashboard.
        dotnet = shutil.which("dotnet") or str(Path.home() / ".dotnet/dotnet")
        subprocess.run(["npm", "exec", "--yes", "--package=pnpm@10.34.10", "--",
                        dotnet, "build", str(project), "-c", "Release", "--disable-build-servers",
                        f"-p:AssemblyVersion={INTRO_VERSION}", f"-p:FileVersion={INTRO_VERSION}"],
                       cwd=root, check=True)
        plugin.mkdir()
        shutil.copy2(project.parent / "bin/Release/net10.0/IntroSkipper.dll", plugin)


def fetch(output: Path) -> None:
    """Build the shared managed plugin. FFmpeg has its own pinned source build."""
    output.mkdir(parents=True, exist_ok=False)
    plugin_url = f"https://codeload.github.com/intro-skipper/intro-skipper/tar.gz/{INTRO_COMMIT}"
    plugin_archive = output / "intro-skipper-source.tar.gz"
    download(plugin_url, plugin_archive, INTRO_SHA256)
    plugin = output / "IntroSkipper"
    build_intro_skipper(plugin_archive, plugin)
    (plugin / "meta.json").write_text(json.dumps({
        "guid": "c83d86bb-a1e0-4c35-a113-e2101cf4ee6b", "name": "Intro Skipper",
        "version": INTRO_VERSION, "targetAbi": "12.0.0.0", "status": 0, "assemblies": [],
    }, indent=2) + "\n")
    (output / "components.json").write_text(json.dumps({
        "introSkipper": {"url": plugin_url, "sha256": INTRO_SHA256},
    }, indent=2) + "\n")


def main() -> None:
    """Require a new explicit output directory."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    fetch(args.output)


if __name__ == "__main__":
    main()
