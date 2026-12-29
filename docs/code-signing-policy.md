# Code signing policy

## Status

**Sweeply releases are not code signed yet.** We are preparing an application to the SignPath Foundation program for open source projects. Until it is accepted and a release says it is signed, treat every download as unsigned and check its published SHA-256.

Once accepted, Windows release files will be signed as follows:

> Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/)

(요약: 아직 서명 전이다. 승인되면 위 문구의 방식으로 Windows 배포 파일을 서명한다.)

## Scope

- Signed (planned): `Sweeply.exe`, `sweeply-mcp.exe`, `sweeply-elevate.exe` in the Windows release ZIP.
- Not covered: the macOS app. It is ad-hoc signed and not notarized; this program does not sign macOS binaries.
- Only binaries built from this repository by GitHub Actions on GitHub-hosted runners are submitted for signing. Locally built files are never signed.
- Every signing request is approved by hand. A release built in two stages (the administrator helper first, then the app that pins the helper's hash) needs both requests approved.

## Team roles

Sweeply is maintained by one person.

| Role | Member |
| --- | --- |
| Authors (may change the code without further review) | [chonghg22](https://github.com/chonghg22) |
| Reviewers (review every change from others, e.g. pull requests) | [chonghg22](https://github.com/chonghg22) |
| Approvers (approve each signing request) | [chonghg22](https://github.com/chonghg22) |

Team members must use multi-factor authentication for both GitHub and SignPath.

## Privacy policy

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

- **Update check** (off by default): when you turn it on, Sweeply asks `api.github.com` for the latest release at launch, at most once a day. The macOS app also asks once when you turn it on, and the Windows app asks each time you press **지금 확인** (check now). It sends no identifiers; the Windows app sends its version in the `User-Agent` header. GitHub sees your IP address ([GitHub privacy statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement)).
- **AI connection (MCP)** (only if you connect it): `sweeply-mcp` talks to your AI app over standard input/output. Scan results, which include file names, paths under your home folder and app names, go to that app, and it may send them to its provider under that provider's privacy policy.
- There is no analytics, telemetry or automatic update.

## What Sweeply changes on your system, and how to remove it

Sweeply changes your system only in response to something you do:

- **Cleaning**: after a confirmation dialog, it deletes caches, logs, temporary files and Trash / Recycle Bin contents permanently, and moves large files, apps and leftovers to the Trash / Recycle Bin.
- **Uninstalling apps (Windows)**: after a confirmation dialog, it runs the app's own uninstaller (Store apps are removed by Windows) and can then remove leftover files and **registry keys**. Registry keys are saved to a `.reg` backup first; if the backup cannot be written, they are not deleted.
- **Administrator helper (Windows)**: to uninstall an app installed for all users, or to remove leftovers in administrator-only locations, Sweeply starts `sweeply-elevate.exe` through a Windows UAC prompt. It handles one request and exits.
- **Startup items and scheduled tasks (Windows)**: the PC care pages can turn them on or off; the previous value is recorded first.
- **AI connection**: when you press the connect button, Sweeply adds its entry to that AI app's configuration after making a backup (for Claude Code it runs `claude mcp add` instead).
- **Installation**: the Windows script installs per user under `%LOCALAPPDATA%\Programs\Sweeply` and registers a Start menu shortcut and an uninstall entry for the current user. The macOS script installs the app and creates the `~/.local/bin/sweeply-mcp` link.

To remove Sweeply:

- Windows: use Settings › Apps, or run `install.ps1 -Uninstall`.
- macOS: see the uninstall section of the [README](../README.md).

Uninstalling leaves your data in place: AI app entries (disconnect in Sweeply first) and configuration backups; on Windows, `%LOCALAPPDATA%\Sweeply` (settings, logs, undo records, registry backups) and, if the administrator helper was used, `%ProgramData%\Sweeply`; on macOS, the preferences file.

## Reporting a problem

If you believe a signed Sweeply file violates this policy, open an [issue](https://github.com/chonghg22/sweeply/issues) or write to support@signpath.io.
