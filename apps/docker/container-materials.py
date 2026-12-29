#!/usr/bin/env python3
# SlopTank modification notice: added or changed by SlopTank on 2026-12-29.
"""Collect the notices and corresponding source of one Linux image."""

import ctypes
import hashlib
import itertools
import json
from pathlib import Path
import runpy
import shutil
import sys
import tarfile


def sha256(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def record_sqlite(server: Path) -> str:
    library = ctypes.CDLL(str(server / "libe_sqlite3.so"))
    library.sqlite3_sourceid.restype = ctypes.c_char_p
    compile_option = library.sqlite3_compileoption_get
    compile_option.argtypes = [ctypes.c_int]
    compile_option.restype = ctypes.c_char_p
    options = itertools.takewhile(bool, map(compile_option, itertools.count()))
    (server / "sqlite-build-options.txt").write_bytes(b"\n".join(options) + b"\n")
    return library.sqlite3_sourceid().decode()


def main() -> None:
    architecture, server_ref, web_ref, version, ffmpeg_run = sys.argv[1:]
    build = Path("/build")
    server = build / "Server"
    source = Path("/source")
    notices = Path("/notices")
    notices.mkdir()
    repository = "https://github.com/aaron13100/Showcellar-server"

    runpy.run_path("apps/macos/build-native.py")["stage_managed_notices"](server)
    sqlite_source_id = record_sqlite(server)
    materials = runpy.run_path("apps/macos/release-materials.py")
    materials["stage_gpl_licenses"](notices)
    rid = "linux-x64" if architecture == "amd64" else "linux-arm64"
    packages, archives = materials["collect_managed_sources"](source, {rid: build}, linux=True)
    sqlite_archive = next(archive for archive in archives if archive["name"] == "SQLite")
    if sqlite_archive["sourceId"] != sqlite_source_id:
        raise ValueError(f"shipped SQLite does not match the retained source: {sqlite_source_id}")

    upstream = build / "upstream"
    intro_archive = source / "intro-skipper-source.tar.gz"
    shutil.copyfile(upstream / intro_archive.name, intro_archive)
    intro_skipper = json.loads((upstream / "components.json").read_text())["introSkipper"]
    materials["verify_source_checksum"](intro_archive, intro_skipper["sha256"])
    with tarfile.open(intro_archive, "r:gz") as archive:
        license_file = next(member for member in archive if member.isfile()
                            and Path(member.name).parts[1:] == ("LICENSE",))
        with archive.extractfile(license_file) as member:
            (notices / "IntroSkipper-LICENSE").write_bytes(member.read())
    intro_skipper["binarySha256"] = sha256(upstream / "IntroSkipper/IntroSkipper.dll")

    for path, name in (
        (Path("LICENSE"), "Server-LICENSE"),
        (Path("/licenses/LICENSE"), "Web-LICENSE"),
        (Path("/licenses/THIRD-PARTY-NOTICES.txt"), "Web-THIRD-PARTY-NOTICES.txt"),
        (server / "THIRD-PARTY-NOTICES.txt", "Server-THIRD-PARTY-NOTICES.txt"),
        (server / "svg-rasterizer/THIRD-PARTY-NOTICES.txt", "SVG-THIRD-PARTY-NOTICES.txt"),
        (Path("apps/docker/README.md"), "README.md"),
    ):
        shutil.copyfile(path, notices / name)

    manifest = {
        "schemaVersion": 1,
        "architecture": architecture,
        "version": version,
        "server": {"repository": repository, "commit": server_ref, "sha256": sha256(source / "server.tar")},
        "web": {"repository": "https://github.com/aaron13100/Showcellar", "commit": web_ref,
                "sha256": sha256(source / "web.tar")},
        "ffmpeg": {"buildRun": f"{repository}/actions/runs/{ffmpeg_run}", "sha256": sha256(Path("/ffmpeg.deb"))},
        "introSkipper": intro_skipper,
        "sourceImage": f"ghcr.io/aaron13100/showcellar-source:{version}",
        "managedSources": packages,
        "managedSourceArchives": archives,
        "sourceFilesSha256": {
            path.relative_to(source).as_posix(): sha256(path)
            for path in sorted(source.rglob("*")) if path.is_file()
        },
    }
    (notices / "sources.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
