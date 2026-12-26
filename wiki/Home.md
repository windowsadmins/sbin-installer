# sbin-installer

`sbin-installer` is a single-executable package installer for Windows, modelled on
macOS `/usr/sbin/installer`. It installs one package file from a path you give it —
no cache, no source repositories, no package database, no daemon.

```powershell
installer --pkg C:\packages\myapp.msi --target /
```

The executable is called `installer.exe`, the flags are the macOS flags
(`--pkg`, `--target`, `--verbose`, `--dumplog`, `--pkginfo`, `--query`, `--vers`),
and the behaviour is the same shape: unpack, run scripts in a defined order, put
files where the package metadata says they go, report an exit code.

It consumes three package formats:

| Format | How it is installed | Metadata source |
|---|---|---|
| `.msi` | In-process via the Windows Installer API (WixToolset DTF), not `msiexec.exe` | MSI `Property` table |
| `.nupkg` | Extract, run `tools/chocolatey*.ps1` with a helper shim, copy content | `.nuspec` |
| `.pkg` | Extract, run `scripts/*.ps1`, copy `payload/` | `build-info.yaml` |

The `.pkg` path is legacy and marked for removal in the source
(`TODO(pkg-sunset)`); new packages should be `.msi`.

`sbin-installer` is the install half of a pair. The build half is
[cimipkg](https://github.com/windowsadmins/cimian-pkg), which is modelled on
munkipkg the same way this tool is modelled on `/usr/sbin/installer`: cimipkg turns
a source directory (`build-info.yaml` + `payload/` + `scripts/`) into a `.msi` or
`.nupkg`, and `sbin-installer` installs the result. See
[Package Format](Package-Format) for the contract between them.

## Quick start

Download `installer-x64.zip` from the
[releases page](https://github.com/windowsadmins/sbin-installer/releases), extract
`installer.exe`, and put it somewhere on `PATH` — or install the MSI, which places
it in `C:\Program Files\sbin` and adds that directory to the machine `PATH`.

Confirm the binary runs and print its version:

```powershell
installer --vers
```

Inspect a package without installing it:

```powershell
installer --pkginfo --pkg C:\packages\myapp.msi
```

Install it, from an elevated shell:

```powershell
installer --pkg C:\packages\myapp.msi --target /
```

Full detail on both steps is in [Installation](Installation) and the
[CLI Reference](CLI-Reference).

## What it deliberately does not do

- No package database, no receipts store, no `--forget`. For `.msi` packages the
  Windows Installer product registration *is* the receipt; for `.nupkg` and `.pkg`
  nothing is recorded beyond the tool's own log file.
- No dependency resolution. `dependencies` in package metadata is never acted on
  (`--pkginfo` shows a count for `.nupkg`).
- No download. The argument is a local (or UNC) path, never a package name.
- No signature enforcement. `--allowUntrusted` is accepted for macOS
  command-line compatibility but the tool performs no signature check to waive —
  see [Security Model](Security-Model).

## Contents

| Page | What is in it |
|---|---|
| [Installation](Installation) | Supported Windows versions, MSI/zip/source install, verification, uninstall |
| [CLI Reference](CLI-Reference) | Every flag, target form, query key, and output format |
| [Package Format](Package-Format) | Directory layout and every metadata key the installer reads, with worked examples |
| [Configuration](Configuration) | Log paths, environment variables passed to scripts, registry keys read |
| [Architecture](Architecture) | Components, install order, where state lives, MSI conflict handling |
| [Coming From /usr/sbin/installer](Coming-From-usr-sbin-installer) | Flag-by-flag mapping from macOS, including what has no equivalent |
| [Exit Codes](Exit-Codes) | Every exit path, plus the MSI error codes that pass through |
| [Security Model](Security-Model) | Elevation rules, script execution policy, what is and is not verified |
| [Troubleshooting](Troubleshooting) | Symptom → cause → fix for the failures the code actually produces |
| [Development](Development) | Repo layout, build, CI, how a release is cut |
| [FAQ](FAQ) | Questions a Mac admin asks in the first week |
