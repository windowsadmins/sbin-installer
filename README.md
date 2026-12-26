# sbin-installer

A lightweight, deterministic package installer for Windows supporting `.msi` and `.nupkg` formats.

Inspired by the elegant simplicity of macOS package installation `/usr/sbin/installer` — this tool provides a simple, Chocolatey-free alternative for installing packages with a clean command-line interface.

This tool follows the Unix philosophy: **Do one thing and do it well.** 

## Why This Exists

Chocolatey is a powerful tool, but it's often excessive for simple package installation tasks. Its package management model is more akin to `brew` on macOS—feature-rich, but with added complexity, state management, and overhead that aren't necessary when you just want to install a package quickly and cleanly.

All we want to run is `installer.exe --pkg /path/to/pkg --target /` on Windows.

### The Problem with Chocolatey

- Maintains its own cache and complex state management
- Requires a "source" concept with folder scanning
- Overly complex for simple package installation
- Heavy dependencies and slow performance
- Uses `.nupkg` extension (we prefer `.msi`)

### This Solution

A minimal, focused installer that:
- **No cache** - runs directly from package location
- **No --source** - you specify `--pkg <pathToPackage>` directly
- **Lightweight** - mimics `/usr/sbin/installer` behavior
- **Deterministic** - predictable, simple operation
- **Native MSI support** - in-process Windows Installer API (msi.dll), no `msiexec` dependency
- **Native .NET** - single executable, no external dependencies

## Package Source Structure

Regardless of output format (`.msi` or `.nupkg`), every cimipkg
project has the same source layout:

```
my-package/
├── build-info.yaml    # Package metadata (required)
├── payload/           # Files to install (optional)
├── .env               # Signing credentials + script variables (optional, gitignored)
└── scripts/           # PowerShell install/uninstall scripts (optional)
    ├── preinstall.ps1
    ├── postinstall.ps1
    └── uninstall.ps1
```

`cimipkg` compiles this into whichever output format you choose. The source
structure never changes — only the packaging does.

## How It Works

### .msi Format (Recommended)

`.msi` is now the **default output format** for [cimipkg](https://github.com/windowsadmins/cimian-pkg)
and the recommended format for all new packages. cimipkg builds MSIs natively
through msi.dll — no WiX Toolset or `msiexec` dependency at build time.

sbin-installer installs cimipkg-built MSIs through the same msi.dll API in-process,
providing better error handling, progress callbacks, and conflict resolution
than shell-out to `msiexec.exe`. It can install any standard MSI, but for
third-party or non-cimipkg MSIs you're generally better off using `msiexec`
directly — sbin-installer's upgrade logic (UpgradeCode detection, conflict
removal) is tuned for the conventions cimipkg embeds.

**What's inside a cimipkg-built MSI:**

| MSI feature | Detail |
|---|---|
| **Payload files** | Embedded in a compressed CAB archive inside the MSI |
| **PowerShell scripts** | Compiled to silent VBScript custom actions with pwsh 7 runtime detection (falls back to powershell.exe 5.1) |
| **build-info.yaml** | Serialized into the `CIMIAN_PKG_BUILD_INFO` MSI property for metadata round-trip |
| **UpgradeCode** | Deterministic UUID v5 derived from `product.identifier` — stable across versions, enables automatic upgrade |
| **File versioning** | PE FileVersion extracted from binaries and stamped in the MSI File table; unversioned files get a synthetic version from the package version so every build overwrites on-disk files |
| **Signing** | Authenticode-signed via `signtool` if a certificate is configured |

**How sbin-installer processes MSIs:**

1. Reads `ProductName`, `ProductVersion`, `UpgradeCode` from the MSI property table
2. Detects conflicting products (by UpgradeCode or display name) — handles WiX-to-cimipkg transitions — and removes them **before** installing, so the new package's files are laid down last
3. Installs the new MSI silently via the in-process Windows Installer API (`ALLUSERS=1`, `REBOOT=ReallySuppress`). **No `REINSTALL`/repair pass** — a plain install lets the cimipkg MSI run its own sequence (scripts via custom actions, payload overwrite via synthetic File.Version, supersede via the Upgrade table). Invoking the repair engine would trip Windows **SecureRepair** and abort with 1603/1625 on managed clients, so it is deliberately never used.
4. Writes a verbose Windows Installer log to `C:\ProgramData\ManagedUtilities\logs\<yyyy-MM-dd>\sbin-installer\cimian_msi_*.log` (see Logging below)

### Logging

Every run appends to `C:\ProgramData\ManagedUtilities\logs\<yyyy-MM-dd>\sbin-installer.log`, one directory per day, created on first use. When that directory is not writable (a non-elevated user) the log falls back to `%LOCALAPPDATA%\sbin-installer\logs\<yyyy-MM-dd>\sbin-installer.log`. Lines are `[yyyy-MM-dd HH:mm:ss] LEVEL message` in local time; the file rolls at 5 MB to `sbin-installer.log.1` through `.5`, newest first. The same entries are also written as JSON lines to `events.jsonl` beside it. Day directories older than 30 days are removed.

The log records each install and uninstall request (package path, target, flags), the exit code and outcome, and the path of the verbose Windows Installer log for that MSI. Verbose MSI logs go in the `sbin-installer` sub-directory next to the tool log and are removed with their day directory. Console output is unchanged and is not the log.

### .nupkg Format (NuGet/Chocolatey)

A `.nupkg` file is a ZIP archive following the NuGet package specification,
commonly used by Chocolatey. Build with `cimipkg --nupkg <project>`.

```
package.nupkg
├── [Content_Types].xml
├── package.nuspec
├── _rels/
│   └── .rels
└── tools/
    ├── chocolateyInstall.ps1         # Payload copy + postinstall scripts
    ├── chocolateyBeforeModify.ps1    # Preinstall scripts (runs before upgrade/uninstall)
    ├── chocolateyUninstall.ps1       # Uninstall script
    └── payload/
        └── example.txt
```

**Chocolatey limitation:** `chocolateyBeforeModify.ps1` only fires when an
existing package is being upgraded or uninstalled — not on a fresh install.
sbin-installer does not have this limitation and runs `chocolateyBeforeModify.ps1`
unconditionally before every install.

### Chocolatey Package Support

`sbin-installer` installs `.nupkg` (NuGet/Chocolatey) packages with automatic compatibility shims:

**What's Supported:**
- All NuGet schema versions (2010/07, 2011/08, 2012/06, 2013/01, etc.)
- Common Chocolatey helper functions automatically shimmed:
  - `Install-ChocolateyPath`, `Install-ChocolateyEnvironmentVariable`
  - `Install-ChocolateyPackage`, `Install-ChocolateyZipPackage`
  - `Get-ChocolateyWebFile`, `Get-ChocolateyUnzip`, `Install-ChocolateyShortcut`
  - Plus utility functions for architecture detection and environment management
- Automatic detection of `tools/chocolatey*.ps1` scripts with helper injection
- Tested with real packages (osquery 5.19.0, and more)

**Example:**
```powershell
installer.exe osquery.5.19.0.nupkg
```

**What's NOT Supported:**
- Package management database and state tracking
- Chocolatey sources/feeds and repository management  
- Automatic dependency resolution
- Package upgrades and side-by-side versions
- All ~50+ Chocolatey helpers (only common ones)

**When to Use:**
- **Yes:** Deploying via Intune, SCCM, or scripts with local/network `.nupkg` files
- **Yes:** Need lightweight, deterministic installation without Chocolatey overhead
- **Yes:** Want macOS-style `/usr/sbin/installer` behavior on Windows
- **No:** Need full package management with dependencies and updates → Use Chocolatey

### Installation Process

**MSI packages:**
1. Read metadata (ProductName, ProductVersion, UpgradeCode) from MSI property table
2. Detect and remove conflicting products (by UpgradeCode or display name) **before** installing
3. Install silently via the in-process Windows Installer API — plain install, **no `REINSTALL`/repair pass**
4. Custom actions (preinstall/postinstall/uninstall) run automatically as part of the MSI sequence

**nupkg packages:**
1. **Extract** the package to a temporary directory
2. **Run pre-install script** (`chocolateyBeforeModify.ps1`)
3. **Mirror payload** to the install location
4. **Run post-install script** (`chocolateyInstall.ps1`)
5. **Clean up** temporary extraction directory

## Usage

### Basic Installation
```bash
installer --pkg package.msi --target /
installer --pkg package.nupkg --target /
installer --pkg "C:\packages\my app.msi"
```

An `.msi` decides where its own files go, so `--target` does not move it.

### Package Information
```bash
installer --pkginfo --pkg package.msi
installer --query RestartAction --pkg package.msi
installer --query name --pkg package.msi
installer --query version --pkg package.msi
```

### System Information
```bash
installer --dominfo
installer --volinfo
installer --vers
```

### Verbose Output
```bash
installer --pkg package.msi --target / --verbose
installer --pkg package.msi --target / --dumplog
```

## Command-Line Options

Closely mirrors macOS `/usr/sbin/installer` options:

| Option | Description |
|--------|-------------|
| `--pkg <path>` | Path to the package file to install (.msi or .nupkg) |
| `--target <device>` | Target directory (`/`, `CurrentUserHomeDirectory`, drive letter, or path) |
| `--pkginfo` | Display package information |
| `--dominfo` | Display domains available for installation |
| `--volinfo` | Display volumes available for installation |
| `--query <flag>` | Query package metadata (`RestartAction`, `name`, `version`, etc.) |
| `--verbose` | Display detailed information |
| `--verboseR` | Display detailed information with simplified progress |
| `--dumplog` | Write log information to standard error |
| `--plist` | Display information in XML plist format |
| `--allowUntrusted` | Accepted for compatibility; has no effect, because package signatures are not verified |
| `--vers` | Display version information |
| `--config` | Display command line parameters |

## Target Resolution

The `--target` parameter supports multiple formats:

- `/` → `C:\` (system root)
- `CurrentUserHomeDirectory` → User's home folder
- `/Volumes/Drive` → `Drive:\` (Windows drive mapping)
- `C` → `C:\` (drive letter)
- Any absolute path → Used directly

## Package Creation with cimipkg

Packages are created using [cimipkg](https://github.com/windowsadmins/cimian-pkg).
MSI is the default output format:

```bash
# Build an MSI (default)
cimipkg <project_directory>

# Build a Chocolatey .nupkg
cimipkg --nupkg <project_directory>
```

### Project Structure

```
project/
├── build-info.yaml    # Package metadata (required)
├── payload/           # Files to install (optional)
├── .env               # Signing credentials + script variables (optional, gitignored)
└── scripts/           # PowerShell install/uninstall scripts (optional)
    ├── preinstall.ps1     # Runs before payload is copied
    ├── postinstall.ps1    # Runs after payload is copied
    └── uninstall.ps1      # Runs when the package is removed
```

### Example build-info.yaml

```yaml
product:
  name: MyApplication
  version: ${TIMESTAMP}
  identifier: com.company.myapplication
  developer: ACME Corp
  description: A sample application package
install_location: C:\Program Files\MyApplication
postinstall_action: none
signing_thumbprint: ${SIGNING_CERT_THUMBPRINT}
```

Any `${NAME}` placeholder in build-info.yaml is resolved from built-in tokens
(`TIMESTAMP`, `DATE`, `DATETIME`), a `.env` file, or process environment
variables. This lets signing credentials stay out of source control. See the
[cimipkg README](https://github.com/windowsadmins/cimian-pkg#placeholders) for
the full placeholder reference.

## Security & Elevation

- **Automatic elevation detection** - Warns when admin rights are required
- **Target validation** - Ensures appropriate permissions for installation paths
- **Script execution** - Runs PowerShell scripts with bypass execution policy
- **No signature verification** - Packages are not checked for a trusted signature. A signature record in a `.pkg` holds a hash and a certificate thumbprint, which is not proof of who built it. Verify packages before handing them to the installer

## Comparison

| Feature | Chocolatey | sbin-installer |
|---------|------------|----------------|
| Cache management | Complex | None |
| Source repositories | Required | Direct file path |
| Package format | `.nupkg` | `.msi` (default) + `.nupkg` |
| MSI support | Via `msiexec` shelling | Native in-process Windows Installer API |
| Dependency resolution | Full tree | Simple list |
| Script support | tools\chocolatey*.ps1 | Yes (Supported via shim + scripts/*.ps1 + MSI custom actions) |
| Chocolatey helpers | Native | Yes (Common helpers shimmed) |
| BeforeModify on fresh install | No | Yes (always runs preinstall) |
| Performance | Slow | Fast |
| Complexity | High | Minimal |
| Package database | Yes | No |
| Use case | Package management | Direct installation |

## Installation

### Quick Start

**MSI Installer (Recommended)**
```bash
msiexec /i installer-x64-<version>.msi /quiet
```

**Portable Executable**
```bash
installer --pkg package.msi --target /
```

### Enterprise Deployment

- **GitHub Actions CI/CD**: Automated builds for x64/ARM64/x86 architectures
- **Code Signing**: Certificate-based signing with timestamp validation
- **Silent Installation**: `msiexec /i installer-x64-<version>.msi /quiet`
- **Elevation Handling**: Auto-detects `sudo` (Win11 22H2+) or PowerShell UAC
- **Path Management**: Uses `%ProgramW6432%` for proper architecture detection

### Development Build
```bash
.\build.ps1
.\build.ps1 -Clean -Test
.\build.ps1 -SkipMsi
.\build.ps1 -Version "2025.09.18.1200"
.\build.ps1 -Configuration Release
```

### Code Signing & Enterprise
```bash
.\build.ps1 -ListCerts
.\build.ps1 -FindCertSubject "Your Company"
.\build.ps1
.\build.ps1 -CertificateThumbprint "THUMBPRINT"
.\build.ps1 -Install
```

### System Installation
```bash
.\build.ps1 -Install
.\install.ps1 -Force
```

**Features:**
- Auto-detects and uses code signing certificates when available
- Auto-detects architecture (x64, ARM64, x86) and uses appropriate Program Files
- Uses `%ProgramW6432%` for x64/ARM64 systems  
- Adds `C:\Program Files\sbin` to system PATH
- Enables `installer` command globally

### Advanced Build Options
```bash
dotnet publish src/installer/installer.csproj --configuration Release --runtime win-x64 --self-contained -o dist
.\build.ps1 -SkipMsi
.\build.ps1 -Version "2025.12.25.1430"
```

**Note**: MSI packaging is included by default but may require elevated permissions on some systems. Use `-SkipMsi` for environments with restricted permissions. Version format follows `YYYY.MM.DD.HHMM` timestamp convention.

## Requirements

- **Windows 10/11** or Windows Server 2019+
- **PowerShell** for script execution
- **Administrator privileges** for system-wide installations


## Documentation

The [wiki](https://github.com/windowsadmins/sbin-installer/wiki) is published from the [`wiki/`](wiki) folder. Change a page there by pull request; edits made directly on the wiki are overwritten.
