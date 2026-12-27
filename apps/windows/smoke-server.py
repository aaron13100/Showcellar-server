# SlopTank modification notice: added or changed by SlopTank on 2026-12-27.
"""Exercise a Linux-published server on a disposable Windows CI runner."""

import argparse
import json
import subprocess
import time
from pathlib import Path
from urllib.error import URLError
from urllib.request import urlopen


BASE_URL = "http://127.0.0.1:8096"
EOF_LOG = "Launcher standard input was closed, stopping the server"
BROWSER_SCRIPT = Path(__file__).resolve().parents[1] / "macos" / "smoke-browser-ui.cjs"


def wait_for_server(process):
    deadline = time.monotonic() + 180
    while time.monotonic() < deadline:
        status = process.poll()
        if status is not None:
            raise RuntimeError(f"Server exited before setup, with stdin still open (exit {status})")
        try:
            with urlopen(f"{BASE_URL}/health", timeout=3) as response:
                if response.status == 200:
                    return
        except (URLError, TimeoutError):
            time.sleep(1)
    raise RuntimeError("The server did not become ready with stdin held open")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server", required=True, type=Path)
    parser.add_argument("--web", required=True, type=Path)
    parser.add_argument("--ffmpeg", required=True, type=Path)
    parser.add_argument("--work-dir", required=True, type=Path)
    args = parser.parse_args()
    work_dir = args.work_dir.resolve()
    work_dir.mkdir()
    media_dir = work_dir / "media"
    media_dir.mkdir()
    media = media_dir / "Windows Smoke Clip.mp4"
    ffmpeg = args.ffmpeg.resolve()
    subprocess.run(
        [
            ffmpeg, "-nostdin", "-hide_banner", "-loglevel", "error",
            "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=24",
            "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo", "-t", "24",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac",
            "-movflags", "+faststart", media,
        ],
        check=True,
        timeout=120,
    )
    media.with_suffix(".nfo").write_text(
        "<movie><title>Windows Smoke Clip</title><lockdata>true</lockdata></movie>",
        encoding="utf-8",
    )
    config_path = work_dir / "browser-config.json"
    config_path.write_text(
        json.dumps(
            {
                "baseUrl": BASE_URL,
                "mediaDirectory": str(media_dir),
                "mediaName": media.name,
                "mediaPath": str(media),
                "libraryName": "Windows Smoke Library",
                "adminName": "windows-smoke",
                "adminPassword": "OnlyForTheWindowsSmoke",
                "workDir": str(work_dir),
                "checkFfmpegHealth": True,
            }
        ),
        encoding="utf-8",
    )

    server = args.server.resolve()
    log_path = work_dir / "server.log"
    with log_path.open("wb") as log:
        process = subprocess.Popen(
            [
                server, "--datadir", work_dir / "data",
                "--webdir", args.web.resolve(), "--ffmpeg", ffmpeg,
            ],
            cwd=server.parent,
            stdin=subprocess.PIPE,
            stdout=log,
            stderr=subprocess.STDOUT,
            creationflags=subprocess.CREATE_NO_WINDOW,
        )
        try:
            wait_for_server(process)
            print("Server ready with launcher stdin open. Running first setup and playback.")
            subprocess.run(
                ["node", BROWSER_SCRIPT, config_path], check=True, timeout=600
            )
            if process.poll() is not None:
                raise RuntimeError(f"Server exited before launcher stdin closed (exit {process.returncode})")

            assert process.stdin is not None
            print("First setup, FFmpeg health and decoded playback passed. Closing launcher stdin.")
            process.stdin.close()
            try:
                status = process.wait(timeout=120)
            except subprocess.TimeoutExpired as error:
                raise RuntimeError("Server stayed alive for 120 seconds after launcher stdin closed") from error
            if status != 0:
                raise RuntimeError(f"Server exited with {status} after launcher stdin closed")
        finally:
            if process.poll() is None:
                process.kill()
                process.wait(timeout=30)
            if process.stdin is not None:
                process.stdin.close()

    if EOF_LOG not in log_path.read_text(encoding="utf-8", errors="replace"):
        raise RuntimeError("Server exited without reporting a launcher stdin shutdown")
    print("Server handled launcher stdin EOF and exited cleanly (exit 0).")


if __name__ == "__main__":
    main()
