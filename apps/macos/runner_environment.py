# SlopTank modification notice: added or changed by SlopTank on 2026-12-24.
"""The only reader of the process environment for the Mac smoke and release checks."""

from __future__ import annotations

import os


def optional(name: str) -> str | None:
    """Return one variable, or None when it is unset."""
    return os.environ.get(name)  # allow-direct-env: this IS the environment adapter


def required(name: str) -> str:
    """Return one variable, failing with its name when it is unset."""
    return os.environ[name]  # allow-direct-env: this IS the environment adapter


def without_prefixes(prefixes: tuple[str, ...]) -> dict[str, str]:
    """Copy the environment, leaving out variables that start with a prefix."""
    return {name: value for name, value in os.environ.items()  # allow-direct-env: this IS the environment adapter
            if not name.startswith(prefixes)}


def in_github_macos() -> bool:
    """Report whether this process runs on a GitHub macOS runner."""
    return optional("GITHUB_ACTIONS") == "true" and optional("RUNNER_OS") == "macOS"
