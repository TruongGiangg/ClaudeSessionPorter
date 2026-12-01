# Install and package Session Porter

## Portable ZIP

On Windows 10 or 11 x64, look for `SessionPorter-<version>-win-x64-portable.zip` on [GitHub Releases](https://github.com/TruongGiangg/ClaudeSessionPorter/releases). Extract the full ZIP into a folder you own. Open `SessionPorter.exe` for the desktop app or run `& .\cli\csp.exe --help` from PowerShell in the extracted folder. Keep the files together. The ZIP includes the .NET runtime.

When a release has only an MSI, use that MSI. The ZIP workflow runs on stable tags in the form `vMAJOR.MINOR.PATCH`. For a rehearsal, push such a tag on a fork with Actions enabled. If an incomplete run leaves a draft release, review the draft and its assets before publishing.

Before building the MSI with Advanced Installer via `build-installer.cmd`, align the version in `Directory.Build.props` with the tag. The installer uses the four-part assembly version in its filename, for example `SessionPorter-0.1.3.0-win-x64.msi` for tag `v0.1.3`. Attach the MSI manually to the same GitHub release.

## Refresh manifests

Run from the repository root in PowerShell after publishing the matching assets. Use `-Tag vMAJOR.MINOR.PATCH` to select a specific release or omit it to use the latest published stable release.

```powershell
.\packaging\update-manifests.ps1
```

The default updates both manifests. Use `-Package WinGet` when only the MSI is available or `-Package Scoop` when only the ZIP is available. The script uses GitHub's SHA-256 asset digest when available and hashes a temporary download otherwise. Pass `-OutputDirectory` to write to a staging directory.

## WinGet

The committed manifests target the published Windows x64 MSI. Validate the directory before submitting.

```powershell
winget validate --manifest .\packaging\winget
```

In a disposable Windows environment, also test the installer using `winget install --manifest .\packaging\winget`. Check that the installer and CLI work before submitting the package.

Check [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs) for an existing package identifier and read its [contribution guide](https://github.com/microsoft/winget-pkgs/blob/master/CONTRIBUTING.md). In your fork, copy the three validated YAML files to `manifests/t/TruongGiangg/SessionPorter/<PackageVersion>/`, using the directory layout and casing of the package if it already exists. Open a pull request against the upstream repository and follow its checks. The package becomes available by identifier after acceptance and indexing.

## Scoop

The committed JSON starts as a template while the public release lacks a portable ZIP. Once a release includes the ZIP, refresh with `-Package Scoop` and install the generated manifest.

```powershell
scoop install .\packaging\scoop\session-porter.json
csp --help
```

The manifest adds a `csp` command shim and a Session Porter Start menu shortcut. Use an isolated Scoop installation or a disposable Windows environment when testing package changes.
