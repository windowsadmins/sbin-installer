# Development

## Repository layout

```text
sbin-installer/
├── src/installer/
│   ├── Program.cs                        command-line surface and dispatch
│   ├── Models/
│   │   ├── BuildInfo.cs                  build-info.yaml and .nuspec models
│   │   └── InstallModels.cs              options, results, PackageInfo, type decisions
│   ├── Services/
│   │   ├── PackageInstaller.cs           .pkg and .nupkg install path
│   │   ├── MsiInstaller.cs               .msi install path via DTF
│   │   └── FileLog.cs                    shared append-only file logger
│   ├── Resources/chocolatey-helpers.ps1  embedded Chocolatey helper shim
│   ├── app.manifest                      longPathAware, Win10/11 supportedOS
│   └── installer.csproj
├── build/pkg/                            cimipkg project template for the MSI
│   ├── build-info.yaml
│   └── scripts/postinstall.ps1
├── examples/                             sample packages and Intune wrappers
├── .github/workflows/{ci,release}.yml
├── build.ps1
├── install.ps1
└── sbin-installer.sln
```

`FileLog.cs` is copied verbatim between several small utilities rather than shared
as a package. It has no dependencies beyond the base class library and no knowledge
of the tool hosting it — keep it that way when editing.

## Prerequisites

- .NET SDK 10.0
- PowerShell 7 for the build scripts
- Windows, for both building and running — the project targets `win-x64` /
  `win-arm64` and the code is annotated `[SupportedOSPlatform("windows")]`
- WiX 6 is pinned as a local dotnet tool in `.config/dotnet-tools.json`
- `cimipkg` on `PATH`, at `tools\cimipkg.exe`, or at
  `C:\Program Files\Cimian\cimipkg.exe` — only needed to build the MSI

## Project settings that matter

| Property | Value | Why |
|---|---|---|
| `TargetFramework` | `net10.0` | |
| `AssemblyName` | `installer` | The binary is `installer.exe`, not `sbin-installer.exe` |
| `RootNamespace` | `SbinInstaller` | |
| `PublishSingleFile` / `SelfContained` | true | One file, no runtime prerequisite |
| `PublishTrimmed` / `TrimMode` | true / `partial` | Keeps the binary small; `YamlDotNet` is a `TrimmerRootAssembly` because it reflects |
| `EnableCompressionInSingleFile` | true | |
| `DebugType` | `embedded` | No separate PDB to ship |
| `LongPathAware` | true | Paired with the manifest setting |

The `chocolatey-helpers.ps1` shim is an `EmbeddedResource`, read at runtime as
`SbinInstaller.Resources.chocolatey-helpers.ps1`, with a filesystem fallback next to
the executable.

Adding a dependency that relies on reflection needs a matching `TrimmerRootAssembly`
entry, or it will fail only in the published single-file build and not in
`dotnet run`.

## Building

The straightforward path:

```powershell
dotnet build src/installer/installer.csproj --configuration Release
```

A publishable single-file binary:

```powershell
dotnet publish src/installer/installer.csproj --configuration Release --runtime win-x64 --self-contained -o dist/x64 -p:PublishSingleFile=true
```

`build.ps1` wraps all of it. With no arguments it builds both architectures, signs
if it can find a certificate, and builds MSIs through cimipkg.

```powershell
.\build.ps1
```

| Parameter | Effect |
|---|---|
| `-Configuration <name>` | Build configuration, default `Release` |
| `-Architecture x64\|arm64\|both\|auto` | Default `both`; `auto` detects the current processor |
| `-Version <string>` | Version stamp. Defaults to a `YYYY.MM.DD.HHMM` timestamp generated at build time |
| `-Clean` | Removes `bin`, `obj`, `dist` before building |
| `-Test` | Reserved — no tests are configured, it prints a notice |
| `-SkipMsi` | Skips cimipkg MSI packaging |
| `-Install` | Installs the built binary to `C:\Program Files\sbin` |
| `-CertificateThumbprint <hex>` | Signs with a specific certificate |
| `-TimeStampServer <url>` | Default `http://timestamp.digicert.com` |
| `-ListCerts` | Lists usable code signing certificates and exits |
| `-FindCertSubject <text>` | Lists certificates matching a subject substring |

The version stamp is applied as `AssemblyVersion`, `FileVersion` and
`InformationalVersion`, which is what makes `--vers` print a meaningful value —
see [Troubleshooting](Troubleshooting#version-reported-by---vers-is-not-the-release-version).

### Code signing

`build.ps1` looks for code signing certificates in `Cert:\CurrentUser\My` and
`Cert:\LocalMachine\My`, preferring one whose subject matches the
`SIGNING_CERT_SUBJECT` environment variable. Nothing is hard-coded to a particular
organization; without that variable and without `-CertificateThumbprint`, the build
falls back to whatever usable certificate it finds, and produces unsigned output if
there is none. Usable means any unexpired certificate that has the Code Signing
usage or a private key, so check which one was picked, or pass
`-CertificateThumbprint`.

```powershell
.\build.ps1 -ListCerts
```

```powershell
$env:SIGNING_CERT_SUBJECT = 'Example Organization'
.\build.ps1
```

The executable is signed before it is staged into the cimipkg payload, so the MSI
contains a signed binary. When `-CertificateThumbprint` is supplied it is passed
through to cimipkg as `--sign-thumbprint`, and cimipkg signs the MSI inline.

### MSI packaging

`build.ps1` stages a cimipkg project under `build\staging-<arch>\`:

```text
build/staging-x64/
├── build-info.yaml     from build/pkg/build-info.yaml with {{VERSION}} and {{ARCHITECTURE}} substituted
├── payload/
│   └── installer.exe
└── scripts/
    └── postinstall.ps1 from build/pkg/scripts/ with {{VERSION}} substituted
```

then runs `cimipkg --verbose <staging dir>` and moves the resulting
`<staging>/build/*.msi` into place. The template:

```yaml
product:
  name: SbinInstaller
  version: "{{VERSION}}"
  identifier: com.github.windowsadmins.sbin-installer
  developer: Windows Admins Open Source
  description: A lightweight package installer for Windows, inspired by macOS /usr/sbin/installer
  architecture: "{{ARCHITECTURE}}"
install_location: 'C:\Program Files\sbin'
postinstall_action: script
```

Note this is cimipkg's *builder* schema, with a nested `product:` block. It is not
the flat schema that `sbin-installer` itself parses out of a legacy `.pkg` — see
[Package Format](Package-Format#build-infoyaml-keys). Do not assume the two are
interchangeable.

The build checks that the cimipkg it found defaults to `.msi` output (2026.04.09 or
later) and skips MSI packaging with a warning if not.

## Tests

There is no test project. `build.ps1 -Test` prints `No tests configured yet`. CI's
only functional check is a smoke test that the published binary starts and prints
its version.

The `examples/` directory is the closest thing to a fixture set: a copy-type `.pkg`
source, an installer-type `.pkg` source, and a `.nupkg` with Chocolatey scripts.
They are useful for manual verification of the archive install path, except that the
installer-type example does not install as shipped: it has no `payload/`, and its
`postinstall.ps1` looks for one relative to `$PSScriptRoot`, so it exits 1.

## CI

`.github/workflows/ci.yml` runs on pull requests to `main` and on pushes to `main`,
on `windows-latest`, with concurrency cancelling superseded runs:

1. Restore `src/installer/installer.csproj`
2. Build Release
3. Publish a `win-x64` single-file self-contained binary
4. Run `installer.exe --vers`

That last step is the whole test suite. A change that breaks startup — a trimming
regression is the usual candidate — fails CI; a change that breaks install
behaviour does not.

## Cutting a release

`.github/workflows/release.yml` triggers on a pushed tag matching `v*`.

```powershell
git tag v2026.09.03.0914
git push origin v2026.09.03.0914
```

The workflow then:

1. Strips the leading `v` from the tag to get the version
2. Publishes `win-x64` and `win-arm64` single-file, self-contained, trimmed
   binaries with that version stamped as `Version`, `AssemblyVersion`,
   `FileVersion` and `InformationalVersion`
3. Smoke-tests the x64 binary with `--vers`
4. Downloads `cimipkg` from the latest `windowsadmins/cimian-pkg` release,
   preferring `cimipkg-win-x64.zip` and falling back to a bare `cimipkg.exe`
5. Stages a cimipkg project per architecture from `build/pkg/`, substituting
   `{{VERSION}}` and `{{ARCHITECTURE}}`, and builds
   `release/installer-<arch>-<version>.msi`
6. Zips each binary to `release/installer-<arch>.zip`
7. Creates the GitHub release with generated notes, prefixed by a build-info
   section naming the .NET SDK version, the runner OS and the workflow run URL,
   and suffixed by signing instructions

Version numbers follow `YYYY.MM.DD.HHMM`. That is not cosmetic — `--vers` only
prints the assembly version when its major component is greater than 2000, and
otherwise substitutes the current timestamp.

**Releases are unsigned by design.** The workflow has no certificate and does not
sign. Signing is an integration step for whoever deploys the tool, and the release
notes say so.

## Conventions

- Comments explain *why*, particularly where a decision looks wrong without
  context. The MSI code is dense with these — no `REINSTALL` because of
  SecureRepair, remove-before-install so files land last, tail-not-head diagnostics
  extraction. Preserve them; each one encodes a failure that was diagnosed the hard
  way.
- Logging must never change behaviour. `FileLog` swallows every exception, verbose
  MSI logs fall back to `%TEMP%`, and pruning is bounded and best-effort.
- Every exit path of an install writes an outcome line to the file log. Keep that
  invariant when adding a new early return.
- The `.pkg` path is marked `TODO(pkg-sunset)` at each of its sites. Do not extend
  it; new work targets `.msi`.
- Console output stays the interactive surface and the file log stays the durable
  record. They are not the same thing and are not expected to match.
