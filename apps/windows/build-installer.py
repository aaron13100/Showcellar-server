#!/usr/bin/env python3
# SlopTank modification notice: added or changed by SlopTank on 2026-12-28.
"""Assemble the public Windows installer, standalone ZIP and matching source."""

from __future__ import annotations

import argparse
import hashlib
import json
import re
import runpy
import shutil
import subprocess
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
WINDOWS = ROOT / "apps/windows"
MACOS = ROOT / "apps/macos"
FFMPEG_RUN = 52105807894
FFMPEG_BUILD_COMMIT = "22f4afe4aafb10227916b2f8af1c4dfe8a2a0fb5"
FFMPEG_BINARIES = {
    "ffmpeg.exe": "d600cbc64f9d51665dc2c003eafb81c6c53ca8502317d3a793b6675f2ef73bea",
    "ffprobe.exe": "9537fc3c89049ec28dd85c1a42f1aa5a5c27828aa9665b9c7b23fe053cc14839",
}
FFMPEG_SOURCE_HASH = "e21dbffacffa3f7e69160d945eae739aecfd6fcebd763244f7cd932035de8e89"
UPSTREAM_INSTALLER_COMMIT = "6952a548230f0b9d4f75ee2335419a794817bba6"
NSSM_URL = "https://repo.jellyfin.org/files/other/nssm.zip"
NSSM_HASH = "d9075f831bc2a4fca5e8f4715652d04959158140310c0a1474fc2f54aae613ef"
NSSM_COMMIT = "897c7ad10ba9542b650f256445d953eff908b985"
NSSM_SOURCE_URL = f"https://codeload.github.com/mobileproxy/nssm/tar.gz/{NSSM_COMMIT}"
NSSM_SOURCE_HASH = "2ab572a68c48bdcf303c5f2b4d5ae6171e861f48039c6ce6894fea1075914dd0"
SHELL_PLUGIN_URL = "https://nsis.sourceforge.io/mediawiki/images/1/1d/ShellExecAsUserUnicodeUpdate.zip"
SHELL_PLUGIN_HASH = "79bdd3e54a9ba9c30af85557b475d2322286f8726687f2e23afa772aac6049ab"
SQLITE_WIN_X64_HASH = "b7385d722c83fb52142a00477a726723745916d22a555711ee89834c1111fb2e"
INTRO_LICENSE_HASH = "3972dc9744f6499f0f9b2dbf76696f2ae7ad8af9b23dde66d6af86c9dfb36986"


def stage_ffmpeg(args: argparse.Namespace, payload: Path, name: str, collector: dict) -> dict:
    """Stage only the exact x64 binaries and source from the accepted FFmpeg job."""
    verify = collector["verify_source_checksum"]
    verify(args.ffmpeg_source, FFMPEG_SOURCE_HASH)
    binary_dir = payload / "ffmpeg"
    binary_dir.mkdir()
    for filename, digest in FFMPEG_BINARIES.items():
        binary = args.ffmpeg / filename
        verify(binary, digest)
        shutil.copy2(binary, binary_dir)
    source_name = f"{name}-ffmpeg-source.tar"
    shutil.copyfile(args.ffmpeg_source, args.output / source_name)
    return {
        "ffmpegComponents": {"win-x64": {
            "version": collector["FFMPEG_VERSION"],
            "binaries": FFMPEG_BINARIES,
            "source": {"repository": collector["FFMPEG_SOURCE_REPOSITORY"],
                       "commit": collector["FFMPEG_SOURCE_COMMIT"]},
            "build": {"runId": FFMPEG_RUN, "workflowCommit": FFMPEG_BUILD_COMMIT,
                      "runUrl": f"{collector['FFMPEG_RUN_REPOSITORY']}/actions/runs/{FFMPEG_RUN}"},
        }},
        "ffmpegCorrespondingSourceKit": {"file": source_name, "sha256": FFMPEG_SOURCE_HASH},
    }


def stage_intro_skipper(payload: Path, materials: Path, work: Path, fetch: dict) -> dict:
    """Build the audited Intro Skipper source with the same ABI adjustment as macOS."""
    upstream = work / "upstream"
    fetch["fetch"](upstream)
    intro = json.loads((upstream / "components.json").read_text(encoding="utf-8"))["introSkipper"]
    metadata = json.loads((upstream / "IntroSkipper/meta.json").read_text(encoding="utf-8"))
    shutil.copytree(upstream / "IntroSkipper", payload / "defaults/intro-skipper")
    shutil.move(upstream / "intro-skipper-source.tar.gz", materials)
    fetch["download"](
        f"https://raw.githubusercontent.com/intro-skipper/intro-skipper/{fetch['INTRO_COMMIT']}/LICENSE",
        payload / "licenses/Intro-Skipper-LICENSE.txt", INTRO_LICENSE_HASH)
    with (upstream / "IntroSkipper/IntroSkipper.dll").open("rb") as stream:
        binary_hash = hashlib.file_digest(stream, "sha256").hexdigest()
    return {"introSkipper": {**intro, "commit": fetch["INTRO_COMMIT"], "version": metadata["version"],
                             "binarySha256": binary_hash, "licenseSha256": INTRO_LICENSE_HASH}}


def stage_installer_components(*, licenses: Path, materials: Path, work: Path, fetch: dict) -> dict:
    """Verify upstream installer components and preserve their attribution and sources."""
    download = fetch["download"]
    nssm = work / "nssm.zip"
    download(NSSM_URL, nssm, NSSM_HASH)
    download(NSSM_SOURCE_URL, materials / "nssm-source.tar.gz", NSSM_SOURCE_HASH)
    with zipfile.ZipFile(nssm) as archive:
        nssm_exe = archive.read("nssm.exe")
    (work / "nssm.exe").write_bytes(nssm_exe)
    (licenses / "NSSM-NOTICE.txt").write_text(
        "NSSM 2.24-101-g897c7ad\nPublic Domain; Author Iain Patterson 2003-2017\n"
        "https://www.nssm.cc/download\n", encoding="utf-8")
    shutil.copy2(WINDOWS / "LICENSE.jellyfin-server-windows.txt", licenses)
    shell_plugin = work / "shell-plugin.zip"
    download(SHELL_PLUGIN_URL, shell_plugin, SHELL_PLUGIN_HASH)
    plugins = work / "plugins"
    plugins.mkdir()
    with zipfile.ZipFile(shell_plugin) as archive:
        shell_dll = archive.read("unicode/ShellExecAsUser.dll")
        (plugins / "ShellExecAsUser.dll").write_bytes(shell_dll)
        (licenses / "ShellExecAsUser-Readme.txt").write_bytes(archive.read("Readme.txt"))
        with zipfile.ZipFile(materials / "ShellExecAsUser-source.zip", "x", zipfile.ZIP_DEFLATED) as source:
            for entry in archive.namelist():
                if entry.startswith("sources/") or entry == "Readme.txt":
                    source.writestr(entry, archive.read(entry))
        vista = archive.read("sources/VistaTools.cxx")
        (licenses / "ShellExecAsUser-VistaTools-NOTICE.txt").write_bytes(vista.split(b"SUMMARY:", 1)[0])
    return {"installerComponents": {
        "jellyfinServerWindows": {"repository": "https://github.com/jellyfin/jellyfin-server-windows",
                                  "commit": UPSTREAM_INSTALLER_COMMIT, "license": "MIT"},
        "nssm": {"url": NSSM_URL, "sha256": NSSM_HASH, "commit": NSSM_COMMIT,
                 "source": NSSM_SOURCE_URL, "sourceSha256": NSSM_SOURCE_HASH,
                 "binarySha256": hashlib.sha256(nssm_exe).hexdigest()},
        "shellExecAsUser": {"url": SHELL_PLUGIN_URL, "sha256": SHELL_PLUGIN_HASH,
                           "binarySha256": hashlib.sha256(shell_dll).hexdigest()},
    }}


def build(args: argparse.Namespace) -> None:
    """Create the portable archive before adding the tray and service wrapper."""
    work = args.work
    work.mkdir(parents=True)
    args.output.mkdir(parents=True)
    name = f"Showcellar-{args.version}-windows-x64"
    payload = work / "payload"
    shutil.copytree(args.server, payload)
    shutil.copytree(args.web / "dist", payload / "jellyfin-web")
    for path in ("jellyfin.exe", "svg-rasterizer/svg-rasterizer.exe", "jellyfin-web/index.html"):
        if not (payload / path).is_file():
            raise ValueError(f"missing Windows payload file: {payload / path}")
    (payload / "licenses").mkdir(exist_ok=True)
    materials = work / "materials"
    materials.mkdir()
    collector = runpy.run_path(str(MACOS / "release-materials.py"))
    fetch = runpy.run_path(str(MACOS / "fetch-components.py"))
    notices = runpy.run_path(str(MACOS / "build-native.py"))
    notices["stage_managed_notices"](payload)
    collector["verify_source_checksum"](payload / "e_sqlite3.dll", SQLITE_WIN_X64_HASH)
    shutil.copyfile(WINDOWS / "sqlite-win-x64-options.txt", payload / "sqlite-build-options.txt")
    components = {
        **stage_ffmpeg(args, payload, name, collector),
        **stage_intro_skipper(payload, materials, work, fetch),
        **stage_installer_components(licenses=payload / "licenses", materials=materials, work=work, fetch=fetch),
    }
    collector["collect_windows"](
        payload=payload, web=args.web, web_ref=args.web_ref, materials=materials,
        output=args.output, source_name=f"{name}-source.tar.gz", components=components)
    shutil.make_archive(str(args.output / name), "zip", root_dir=payload)

    icon = work / "Showcellar.ico"
    convert = shutil.which("magick") or "convert"
    subprocess.run([convert, "-background", "none", str(MACOS / "art/app-icon.svg"),
                    "-define", "icon:auto-resize=256,128,64,48,32,16", str(icon)],
                   check=True, timeout=60)
    tray = work / "tray"
    subprocess.run(
        ["dotnet", "build", str(WINDOWS / "tray/ShowcellarTray.csproj"), "-c", "Release",
         "-o", str(tray), f"-p:ApplicationIcon={icon}"], cwd=ROOT, check=True, timeout=600)
    shutil.copy2(tray / "ShowcellarTray.exe", payload)
    for config in tray.glob("ShowcellarTray.exe.config"):
        shutil.copy2(config, payload)
    shutil.copy2(work / "nssm.exe", payload)
    subprocess.run(
        ["makensis", f"-DPAYLOAD={payload}", f"-DOUTPUT={args.output / (name + '.exe')}",
         f"-DVERSION={args.version}", f"-DICON={icon}", f"-DPLUGIN_DIR={work / 'plugins'}",
         str(WINDOWS / "showcellar.nsi")], check=True, timeout=900)


def main() -> None:
    """Accept the published win-x64 tree, pinned component artifacts and build destinations."""
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("server", "web", "ffmpeg", "ffmpeg-source", "work", "output"):
        parser.add_argument(f"--{name}", type=lambda path: Path(path).resolve(), required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--web-ref", required=True)
    args = parser.parse_args()
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", args.version):
        parser.error("--version must have three numeric parts")
    if not re.fullmatch(r"[0-9a-f]{40}", args.web_ref):
        parser.error("--web-ref must be the full web commit")
    build(args)


if __name__ == "__main__":
    main()
