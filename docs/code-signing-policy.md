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

- **Update check** (off by default): when you turn it on, Sweeply asks `api.github.com` for the latest release, at most once a day at launch. It sends no identifiers; the Windows app sends its version in the `User-Agent` header. GitHub sees your IP address ([GitHub privacy statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement)).
- **AI connection (MCP)** (only if you connect it): `sweeply-mcp` talks to your AI app over standard input/output. Scan results, which include file names, paths under your home folder and app names, go to that app, and it may send them to its provider under that provider's privacy policy.
- There is no analytics, telemetry or automatic update.

## What Sweeply changes on your system, and how to remove it

Sweeply deletes or moves files only after a confirmation dialog. The Windows PC care pages can turn startup items and scheduled tasks on or off.

- Windows: installs per user under `%LOCALAPPDATA%\Programs\Sweeply`. Uninstall from Settings › Apps, or run `install.ps1 -Uninstall`.
- macOS: see the uninstall section of the [README](../README.md).

## Reporting a problem

If you believe a signed Sweeply file violates this policy, open an [issue](https://github.com/chonghg22/sweeply/issues) or write to support@signpath.io.
