# Package Format

This page documents the package layouts `sbin-installer` reads and every metadata
key it acts on. The build side of the contract is
[cimipkg](https://github.com/windowsadmins/cimian-pkg) — one source directory, three
possible outputs.

```text
my-package/
├── build-info.yaml
├── payload/
├── scripts/
│   ├── preinstall.ps1
│   ├── postinstall.ps1
│   └── uninstall.ps1
└── .env
```

cimipkg compiles that into a `.msi` (default) or a `.nupkg`. The legacy `.pkg`
output is a ZIP of the source directory more or less verbatim, and is the only
format where `sbin-installer` parses `build-info.yaml` itself.

Which of the three you hand `installer.exe` changes a great deal about what
happens, so each is documented separately below.

---

## `.msi` — the current format

An MSI is a self-contained database; `sbin-installer` does not extract it and does
not read any YAML from it. It opens the MSI read-only and reads these properties
before installing:

| Property read | Used for |
|---|---|
| `ProductName` | Log lines, conflict detection by display name, locating custom-action logs |
| `ProductVersion` | Log lines and the success message |
| `UpgradeCode` | Finding other installed versions of the same product to remove first |
| `ProductCode` | Excluding the exact product being installed from the conflict list |

None of these are required — every read is wrapped and a failure just leaves the
value empty, with `ProductName` defaulting to `Unknown`. A product named `Unknown`
is skipped by display-name conflict matching.

The properties `sbin-installer` *sets* on every install are fixed:

```text
REBOOT=ReallySuppress ALLUSERS=1 MSIRESTARTMANAGERCONTROL=Disable
```

There is deliberately no `REINSTALL` or `REINSTALLMODE`. Invoking the Windows
Installer repair path trips SecureRepair on managed clients and aborts with
1603/1625, so the tool always performs a plain install and lets the MSI's own
sequence do the work. Conflicting products are removed *first*, so the new
package's files are laid down last. The full sequence is in
[Architecture](Architecture#msi-install-sequence).

Scripts in an MSI are custom actions authored by the builder, not files
`sbin-installer` runs. When the MSI came from cimipkg, its custom actions log
through `Session.Log` with `CimianPreinstall` / `CimianPostinstall` /
`CimianUninstall` markers, and `sbin-installer` mines those lines out of the verbose
log when an install fails — see [Troubleshooting](Troubleshooting).

---

## `.nupkg` — NuGet / Chocolatey

A `.nupkg` is a ZIP. It is extracted to a temporary directory and inspected.

```text
package.nupkg
├── [Content_Types].xml
├── package.nuspec
├── _rels/
│   └── .rels
├── tools/
│   ├── chocolateyBeforeModify.ps1
│   ├── chocolateyBeforeInstall.ps1
│   └── chocolateyInstall.ps1
└── lib/
    └── ...content...
```

### `.nuspec` keys read

The nuspec is parsed with all XML namespaces stripped, so any NuGet schema version
(2010/07 through 2013/01 and later) deserializes. Only the first `*.nuspec` in the
archive root is used; extra ones produce a warning and are ignored.

| Element | Path | Used for |
|---|---|---|
| `id` | `metadata/id` | `--query id`; package name fallback |
| `version` | `metadata/version` | Package version |
| `title` | `metadata/title` | Preferred package name |
| `authors` | `metadata/authors` | `--query author` |
| `owners` | `metadata/owners` | `--pkginfo` |
| `description` | `metadata/description` | `--query description` |
| `summary` | `metadata/summary` | Parsed, not displayed |
| `releaseNotes` | `metadata/releaseNotes` | Parsed, not displayed |
| `copyright` | `metadata/copyright` | `--pkginfo` |
| `language` | `metadata/language` | Parsed, not displayed |
| `tags` | `metadata/tags` | `--pkginfo` |
| `licenseUrl` | `metadata/licenseUrl` | `--query license` fallback |
| `license` | `metadata/license` (`type` attribute + text) | `--query license` |
| `projectUrl` | `metadata/projectUrl` | `--pkginfo` |
| `iconUrl` | `metadata/iconUrl` | Parsed, not displayed |
| `requireLicenseAcceptance` | `metadata/requireLicenseAcceptance` | Parsed, never enforced |
| `dependencies/dependency` | `id`, `version`, `include`, `exclude` attributes | Counted in `--pkginfo`; never resolved |
| `frameworkDependencies/frameworkDependency` | `assemblyName`, `targetFramework` | Parsed, not displayed |
| `files/file` | `src`, `target`, `exclude` attributes | Parsed, not used to place files |

A name that looks like a reverse-domain identifier (contains dots, no spaces) is
reduced to its last segment: `com.example.tools.SampleTask` displays as
`SampleTask`.

### Scripts

| File | When it runs |
|---|---|
| `tools/chocolateyBeforeModify.ps1` | Before the content copy, ahead of any other pre-script |
| `tools/chocolateyBeforeInstall.ps1` | Before the content copy |
| `tools/chocolateyInstall.ps1` | After the content copy |

All are optional. `chocolateyBeforeModify.ps1` is where cimipkg puts the preinstall
script of a `.nupkg`.

`scripts/preinstall.ps1` and `scripts/postinstall.ps1` inside a `.nupkg` also run,
and each takes precedence over the Chocolatey script for the same phase. They are
run as [`.pkg` scripts](#scripts-1), and because `scripts/` is not excluded from
the content, it is copied along with it.

`sbin-installer` runs `chocolateyBeforeModify.ps1` on every install, including a
fresh one, whereas the Chocolatey engine only fires it on upgrade or uninstall. A
Chocolatey script that throws or ends with a non-zero `exit` fails the install;
3010 and 1641 count as success.

Chocolatey scripts are executed with a helper shim dot-sourced ahead of them, so a
useful subset of the Chocolatey helper functions is available without Chocolatey
being installed:

```text
Install-ChocolateyPath              Install-ChocolateyEnvironmentVariable
Install-ChocolateyPackage           Install-ChocolateyZipPackage
Get-ChocolateyWebFile               Get-ChocolateyUnzip
Install-ChocolateyShortcut          Get-OSArchitectureWidth
Get-EnvironmentVariable             Update-SessionEnvironment
Write-ChocolateySuccess             Write-ChocolateyFailure
```

These are simplified versions. `Get-ChocolateyWebFile` accepts `-Checksum` and
`-ChecksumType` but never verifies them, and `Install-ChocolateyPackage` takes a
local `-File` or `-File64` only, with no `-Url`.

Anything outside that list is undefined and the script will fail on it. No
Chocolatey uninstall script is executed — `chocolateyUninstall.ps1` is never
invoked by this tool.

### Content placement

Payload for a `.nupkg` is "everything except the metadata": all files under the
extraction root, excluding `*.nuspec`, anything whose path starts with `_rels`,
`package` or `tools` (a root file such as `package.json` included), and anything
inside a folder with one of those three names at any depth, as well as the
`[Content_Types].xml` and `.signature.p7s` files at the root. So `lib/`, `content/`
and most loose root files are content; `tools/` is scripts.

Because a nuspec has no `install_location`, the destination is inferred:

| Condition | Destination |
|---|---|
| Payload contains any `.msi`, or a file whose name contains `setup`/`installer`/`install`, or a vendor-style `*_win.exe` | Nothing is copied — treated as an installer-type package, scripts do the work from the temp directory |
| Payload contains `.ttf` or `.otf` files | `C:\Windows\Fonts\` |
| Otherwise | `C:\Program Files\<package name>\` |
| Package name unavailable | `C:\ProgramData\` |

This heuristic is the weakest part of `.nupkg` support. If you control the package,
build an `.msi` instead and get an explicit install location.

---

## `.pkg` — legacy format

The source in this repository marks the `.pkg` path `TODO(pkg-sunset)`; it still
works and is documented here because existing packages use it, but new packages
should be `.msi`.

A `.pkg` is a ZIP with this layout:

```text
package.pkg
├── build-info.yaml
├── payload/
│   └── ...files to copy...
└── scripts/
    ├── preinstall.ps1
    └── postinstall.ps1
```

### `build-info.yaml` keys

The installer's YAML reader ignores unmatched properties, so unknown keys are
silently dropped. It also reads the `product:` block cimipkg writes, filling an empty
`name`, `version`, `description`, `license` or `homepage` from the key of the same
name (`url` for `homepage`), and `author` from `developer`. These are the top-level
keys it binds:

| Key | Type | Default | Effect |
|---|---|---|---|
| `name` | string | empty | Package name in output and `--query name` / `--query id` |
| `version` | string | empty | Version in output and `--query version` |
| `description` | string | empty | `--pkginfo`, `--query description` |
| `author` | string | empty | `--pkginfo`, `--query author` |
| `license` | string | empty | `--query license` |
| `homepage` | string | empty | Parsed, not displayed |
| `dependencies` | list of strings | empty | Parsed; never resolved or installed |
| `target` | string | `/` | Parsed and shown by `--pkginfo`; the effective target comes from `--target` |
| `install_location` | string | empty | **The switch between copy-type and installer-type.** See below |
| `restart_action` | string | `None` | Returned by `--query RestartAction`; printed after a successful install when not `None` |

`install_location` is honoured exactly as written and no default is ever
substituted:

| `install_location` | Payload present? | Behaviour |
|---|---|---|
| A path | yes | **Copy-type.** Payload is copied into that path. Absolute paths are used as-is; a relative path is joined onto the resolved `--target` root |
| Empty or whitespace | yes | **Installer-type.** Nothing is copied; the payload stays in the temp extraction directory for the scripts to use |
| anything | no | Script-only package; nothing is copied |

The copy is **additive**. Existing files at the destination are inventoried before
the copy and checked afterwards; nothing is deleted, and files that go missing
during the install are reported as a warning. Two packages can share an
`install_location` safely.

### Scripts

| File | When it runs | Failure behaviour |
|---|---|---|
| `scripts/preinstall.ps1` | Before the payload copy | Install aborts, exit code is the script's |
| `scripts/postinstall.ps1` | After the payload copy | Install aborts, exit code is the script's |

`scripts/uninstall.ps1` is part of the cimipkg source layout and is compiled into
the MSI, but `sbin-installer` never executes it from a `.pkg`.

Scripts run under PowerShell 7 (`pwsh.exe`) when it can be found, otherwise Windows
PowerShell 5.1, always with `-ExecutionPolicy Bypass`. The working directory is the
extraction root, *not* `payload/`. The payload path is provided in four environment
variables, and is also injected into the script as `$payloadRoot` before execution —
see [Configuration](Configuration#environment-variables-visible-to-scripts).

The script runs from a rewritten copy in `%TEMP%`, so `$PSScriptRoot` does not point
at `scripts/`. A `param(` block spanning several lines, or a comment ahead of
`param()`, can be broken by the injected assignment.

---

## Worked example — a copy-type `.pkg`

Source directory:

```text
example-package/
├── build-info.yaml
├── payload/
│   └── example.txt
└── scripts/
    ├── preinstall.ps1
    └── postinstall.ps1
```

`build-info.yaml`:

```yaml
name: "example-package"
version: "1.0.0"
description: "Example package for testing sbin-installer"
author: "Example Author"
license: "MIT"
homepage: "https://example.com"
target: "/"
install_location: "Program Files\\Example Package"
restart_action: "None"
dependencies: []
```

`scripts/preinstall.ps1`:

```powershell
Write-Host "Running pre-install script for example package..."
Write-Host "Pre-install completed successfully"
```

`scripts/postinstall.ps1`:

```powershell
$installed = Join-Path 'C:\Program Files\Example Package' 'example.txt'
if (-not (Test-Path $installed)) {
    Write-Error "Payload missing at $installed"
    exit 1
}
Write-Host "Post-install completed successfully"
```

Installing it:

```powershell
installer --pkg C:\packages\example-package.pkg --target / --verbose
```

`install_location` is relative, so it is joined onto the resolved target root
`C:\`, giving `C:\Program Files\Example Package`. That path is under
`C:\Program Files`, so elevation is required; without it the install stops before
doing anything and exits 1.

## Worked example — an installer-type `.pkg`

The only difference is an empty `install_location`. The payload is *not* copied;
the script reaches it through the injected `$payloadRoot`.

```yaml
name: "installer-type-example"
version: "1.0.0"
description: "Runs a vendor installer from the payload"
author: "Example Author"
license: "MIT"
target: "/"
install_location:
restart_action: "None"
dependencies: []
```

```powershell
$setup = Join-Path $payloadRoot 'setup.exe'
if (-not (Test-Path $setup)) {
    Write-Error "Setup not found at $setup"
    exit 1
}
$p = Start-Process -FilePath $setup -ArgumentList '/S' -Wait -PassThru
exit $p.ExitCode
```

Because the script's exit code becomes the installer's exit code, propagating the
vendor installer's code is usually what you want.

## Worked example — a `.nupkg`

`test-package.nuspec`:

```xml
<?xml version="1.0" encoding="UTF-8"?>
<package xmlns="http://schemas.microsoft.com/packaging/2010/07/nuspec.xsd">
  <metadata>
    <id>test-package</id>
    <version>1.2.3</version>
    <title>Test Package</title>
    <authors>Example Author</authors>
    <owners>Example Owner</owners>
    <description>A test NuGet package</description>
    <tags>test chocolatey installer</tags>
    <licenseUrl>https://opensource.org/licenses/MIT</licenseUrl>
    <projectUrl>https://example.com/test-package</projectUrl>
    <requireLicenseAcceptance>false</requireLicenseAcceptance>
  </metadata>
  <files>
    <file src="tools\**" target="tools" />
    <file src="lib\**" target="lib" />
  </files>
</package>
```

`tools/chocolateyInstall.ps1`:

```powershell
$packageName = 'test-package'
$installDir = Join-Path $env:ProgramFiles $packageName
if (-not (Test-Path $installDir)) {
    New-Item -ItemType Directory -Path $installDir -Force | Out-Null
}
$libDir = Join-Path (Get-Location) 'lib'
if (Test-Path $libDir) {
    Copy-Item -Path "$libDir\*" -Destination $installDir -Recurse -Force
}
```

```powershell
installer --pkg C:\packages\test-package.1.2.3.nupkg
```

## Format comparison

| | `.msi` | `.nupkg` | `.pkg` |
|---|---|---|---|
| Metadata | MSI `Property` table | `.nuspec` | `build-info.yaml` |
| Explicit install location | Yes (MSI directory table) | No — inferred | Yes (`install_location`) |
| Pre-script | MSI custom action | `tools/chocolateyBeforeModify.ps1`, `tools/chocolateyBeforeInstall.ps1` | `scripts/preinstall.ps1` |
| Post-script | MSI custom action | `tools/chocolateyInstall.ps1` | `scripts/postinstall.ps1` |
| Uninstall support | Yes, via Windows Installer | No | No |
| Upgrade / supersede | Yes, via `UpgradeCode` | No | No |
| Recorded in Programs and Features | Yes | No | No |
| Status | Recommended | Supported | Legacy, slated for removal |
