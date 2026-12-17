# edgecli

A .NET 11 command-line tool for managing Microsoft Edge profiles on Windows.

## Build / install

```powershell
dotnet build
# or install as a global tool
dotnet pack src/EdgeCli -o nupkg
dotnet tool install -g edgecli --add-source ./nupkg
```

## Install with winget

```powershell
winget install ModelonSolutions.EdgeCli
```

## CI and releases

`.github/workflows/build.yml` builds and tests x64 and arm64 single-file exes on every push and pull request
(versioned `0.0.0-ci.<run number>`, nothing is published).

To release, push a version tag, or use **Actions > build > Run workflow** and enter a version:

```powershell
git tag v1.2.0
git push origin v1.2.0
```

Versions must be `major.minor.patch` (no leading zeros, each part at most 65535) because MSIX and winget
require it. Re-running a release job is safe: it replaces the release's files, and it skips the winget
submission if that version is already in winget-pkgs.

A release `v<version>` contains:

- `edgecli-<version>-win-x64.zip` / `-win-arm64.zip`: portable exe, used by winget
- `edgecli_<version>.msixbundle`: MSIX for x64 + arm64 (adds `edgecli` to the PATH through an app execution alias)
- `edgecli-signing.cer`: only when the bundle is self-signed
- `winget-manifests-<version>.zip`: ready-to-submit winget manifests

Optional repository settings:

| Name | Kind | Purpose |
| --- | --- | --- |
| `MSIX_CERTIFICATE` | secret | Base64 of a code-signing `.pfx`. Without it the MSIX is self-signed. |
| `MSIX_CERTIFICATE_PASSWORD` | secret | Password of that `.pfx`. |
| `MSIX_PUBLISHER` | variable | Publisher for self-signed builds (default `CN=Modelon Solutions`). |
| `WINGET_TOKEN` | secret | GitHub PAT (`public_repo`) used by `wingetcreate` to open the winget-pkgs PR on each release. |

To install a self-signed MSIX, first import `edgecli-signing.cer` into *Local Machine > Trusted People*.

**winget submissions** are automatic once `WINGET_TOKEN` is set. If the package isn't in
[winget-pkgs](https://github.com/microsoft/winget-pkgs) yet, the release submits the generated manifests
as a new package. After that is merged, each release is submitted as an update. While a
new-package PR is still waiting for review, later releases skip winget with a warning instead of
opening a duplicate PR.

## Commands

```powershell
edgecli profile list [--json]
edgecli profile create "Work" [--accept-warning]
edgecli profile delete "Work" [-y] [--accept-warning]
edgecli profile export [-p Work -p "Profile 2"] [--include-bookmarks | --no-bookmarks] [-o profiles.json]
edgecli profile import profiles.json [--accept-warning]

edgecli favorites list [-p Work | -a you@contoso.com] [-f "Favorites bar/Dev"] [-s github] [--flat]

edgecli workspace list [-p Work | -a you@contoso.com | --all]
edgecli workspace open "My workspace" [-p Work | -a you@contoso.com]
```

Every `list` command accepts `--json`, `--csv` or `--tsv` (default: aligned table).

```powershell
edgecli profile list --csv > profiles.csv

edgecli open https://github.com -p Work [--new-window] [--inprivate]
edgecli app outlook.office.com -p Work [--width 1200 --height 800] [--x 0 --y 0]
edgecli app outlook.office.com -p Work --shortcut [--name "Outlook"] [--folder <dir>]
```

Profiles can be referenced by display name (`Work`) or directory (`Profile 1`).
`open` and `app` also accept `--account <email>` (`-a`) to pick the profile signed in with that account:

```powershell
edgecli open github.com -a someone@contoso.com
edgecli app outlook.office.com -a someone@contoso.com --shortcut
```

Global options: `--user-data-dir` (use another Edge data folder) and `--edge-path` (custom `msedge.exe`).

## Notes

- **Warning:** `profile create`, `profile delete` and `profile import` modify Edge's files directly.
  This is undocumented and unsupported by Microsoft, and may cause unwanted results (such as lost or
  corrupted profiles). Use them at your own risk; edgecli is not responsible for any resulting damage
  or data loss. Each of these commands prints this warning and asks `Continue? [y/N]`; pass
  `--accept-warning` (or `--acceptWarning`) to accept it without the prompt, e.g. in scripts.
- `create`, `delete` and `import` edit Edge's `Local State` file, which Edge overwrites on exit,
  so Edge must be fully closed (including background / startup boost). Pass `--close-edge` to
  close the Edge instance that uses the target data folder.
- A backup of `Local State` is written to `Local State.edgecli.bak` before each change.
- Import skips profiles whose name already exists. Bookmarks are restored only for newly created profiles.
- Export holds profile definitions, the signed-in account (email, name, account type, tenant,
  sync state) and favorites. By default, favorites are exported only for profiles that are not
  syncing (no account, or sync turned off). Synced profiles get them back by signing in.
  `--include-bookmarks` exports favorites for every profile, and `--no-bookmarks` for none. Passwords, cookies, sign-in tokens and history are not included.
- Edge Workspaces are stored in the account's OneDrive. `workspace list` reads the local index Edge
  keeps, and `workspace open` uses Edge's own `--launch-workspace` switch. Export lists each
  profile's workspaces for reference. They can't be recreated by import, but they return when
  the account signs in.
- Import cannot sign a profile in. It creates the profile and prints which account to sign in with.
