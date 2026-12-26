# Installation

`sbin-installer` is a single self-contained executable named `installer.exe`. It
carries its own .NET runtime, so nothing needs to be installed alongside it.

## Requirements

| | |
|---|---|
| Operating system | Windows 10 and Windows 11 (the application manifest declares support for both); Windows Server on the same kernels |
| Architectures | x64 and ARM64. No x86 release binary is published |
| Runtime | None — the binary is self-contained |
| PowerShell | Required only to run package scripts. PowerShell 7 (`pwsh.exe`) is preferred, Windows PowerShell 5.1 is the fallback |
| Privileges | Administrator for anything installing into `C:\Program Files`, `C:\Windows`, `C:\ProgramData`, `C:\System` or `C:\`, and for any installer-type or script-only package that carries a script |

Long-path support is compiled in (`longPathAware`), so with `LongPathsEnabled` set
in the registry the tool can extract packages whose paths exceed 260 characters.

## Install methods

### MSI (recommended)

Each release publishes `installer-x64-<version>.msi` and
`installer-arm64-<version>.msi`. They install `installer.exe` to
`C:\Program Files\sbin` and add that directory to the machine `PATH`.

```powershell
msiexec /i installer-x64-2026.09.03.0914.msi /quiet
```

`PATH` changes are not picked up by already-running shells. Open a new one.

### Portable zip

`installer-x64.zip` and `installer-arm64.zip` each contain just `installer.exe`.
Extract it anywhere and run it by path, or put its directory on `PATH` yourself.

```powershell
Expand-Archive -Path installer-x64.zip -DestinationPath C:\Tools\sbin
```

```powershell
C:\Tools\sbin\installer.exe --vers
```

This is the right choice for a bootstrap context — a machine that has no package
tooling yet and needs `installer.exe` in order to install everything else.

### From source

Requires the .NET 10 SDK. The repository's build script produces both
architectures, and optionally the MSIs.

```powershell
git clone https://github.com/windowsadmins/sbin-installer.git
```

```powershell
cd sbin-installer
```

```powershell
.\build.ps1 -SkipMsi
```

Output lands in `dist\x64\installer.exe` and `dist\arm64\installer.exe`. See
[Development](Development) for the full build matrix, code signing and MSI
packaging.

To install a locally built binary to `C:\Program Files\sbin` and add it to `PATH`:

```powershell
.\install.ps1 -SourcePath .\dist\x64\installer.exe
```

The script elevates itself if it is not already elevated, preferring `sudo` on
Windows 11 22H2 and later and falling back to a UAC prompt. `-Force` skips the
overwrite confirmation. `-SourcePath` names the binary to install; its default is
`.\dist\x64\installer.exe`, or `.\dist\arm64\installer.exe` on ARM64.

### Deploying with a management tool

The repository carries example Intune wrappers under `examples/intune-scripts/`:
an install command that copies the executable into `C:\Program Files\sbin` and
extends the machine `PATH`, an uninstall command that reverses the copy, and a
detection script.

The detection script's logic — both conditions must hold:

```powershell
$targetPath = "C:\Program Files\sbin\installer.exe"
$pathEnv = [Environment]::GetEnvironmentVariable("PATH", "Machine")

if ((Test-Path $targetPath) -and ($pathEnv -like "*C:\Program Files\sbin*")) {
    Write-Output "sbin-installer is installed"
    exit 0
} else {
    exit 1
}
```

For an MSI deployment, detect on the product code from the MSI instead.

## Verification

Confirm the binary runs and reports a version:

```powershell
installer --vers
```

Confirm it can read a package end to end without installing anything:

```powershell
installer --pkginfo --pkg C:\packages\myapp.msi
```

Confirm it can see the machine, which requires no package at all:

```powershell
installer --volinfo
```

### Release artifacts are unsigned

Binaries and MSIs published on the GitHub releases page are built by a public
GitHub Actions workflow and are **not** code-signed. Every release's notes carry
the build environment and a link to the workflow run that produced it.

Sign them with your own certificate before distributing them inside an
organization. Sign the executable first, then the MSI containing it:

```powershell
$cert = "Your Certificate Name"
$timestampUrl = "http://timestamp.digicert.com"
signtool sign /fd SHA256 /tr $timestampUrl /td SHA256 /n $cert .\installer.exe
```

```powershell
signtool sign /fd SHA256 /tr $timestampUrl /td SHA256 /n $cert .\installer-x64-2026.09.03.0914.msi
```

`build.ps1` can do both as part of a local build — see
[Development](Development#code-signing).

## Uninstall

If you installed the MSI, remove it the normal way:

```powershell
msiexec /x installer-x64-2026.09.03.0914.msi /quiet
```

Or by product code, which survives not having the original file:

```powershell
Get-CimInstance Win32_Product | Where-Object Name -eq 'SbinInstaller'
```

If you copied the executable in by hand, delete it and tidy `PATH`:

```powershell
Remove-Item 'C:\Program Files\sbin\installer.exe' -Force
```

The example Intune uninstall command deletes the executable and removes the
directory if empty, but does not clean `PATH` — that has to be done deliberately.

### Leftovers

Uninstalling does not remove the log directory. Clear it manually if you want it
gone:

```powershell
Remove-Item 'C:\ProgramData\ManagedUtilities\logs\*\sbin-installer*' -Recurse -Force
```

`C:\ProgramData\ManagedUtilities\logs` is shared with other small utilities that use
the same logging convention, and inside each `yyyy-MM-dd` day directory so is
`events.jsonl`. The glob above targets only this tool's files: `sbin-installer.log`,
its `.1`–`.5` generations, and the `sbin-installer` sub-directory of verbose MSI
logs. Do not delete the day directories themselves or `events.jsonl` — both belong
to every tool that logged that day. This tool's records inside `events.jsonl` carry
`"tool":"sbin-installer"` and can be filtered out if you need them gone:

```powershell
Get-ChildItem 'C:\ProgramData\ManagedUtilities\logs\*\events.jsonl' | ForEach-Object {
  (Get-Content $_) | Where-Object { $_ -notmatch '"tool":"sbin-installer"' } | Set-Content $_
}
```

Day directories older than 30 days are removed only when a tool using this log
convention runs again and writes a log entry. If none does, they stay until you
delete them.

## Upgrading

Installing a newer MSI over an older one is handled by Windows Installer. If you
use `installer.exe` to install its own MSI, the conflict logic described in
[Architecture](Architecture#msi-install-sequence) removes the prior version first —
which means the running executable is replacing itself. Prefer `msiexec` or your
management tool for upgrading `sbin-installer` itself.
