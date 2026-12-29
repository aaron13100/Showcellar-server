<!-- SlopTank modification notice: added or changed by SlopTank on 2026-09-20, 2026-10-14, 2026-10-31, 2026-11-15, 2026-12-22, 2026-12-24, 2026-12-27. -->

# Git hooks in this fork

Install the public-boundary guard from the parent mediaserver checkout.

    tools/install-public-boundary-guard.sh SlopTank-server

Use `--force` when replacing the legacy pre-commit symlink. Keep the local `core.hooksPath` set by the installer. It points Git at the common hooks directory shared by all worktrees. The inherited pre-push hook alone does not run the repository's outgoing history check.

The managed hooks check the index before commits and merges, check outgoing history before pushes, and delegate to the machine-wide hooks. For this server checkout, `REPO_GATES` runs the main checkout's tracked `.githooks/pre-commit` from the worktree making the commit. This checks GPLv2 modification notices against the staged files even on branches with an older hook.

Scope each commit with an explicit pathspec.

    git commit -m "Update hook documentation" -- .githooks/README.md

On December 6, 2026, a scratch checkout with the local hooks path accepted a scoped text-file commit. The machine-wide `lint-delta-staged` gate rejected a separate staged Python file with Ruff F821.
