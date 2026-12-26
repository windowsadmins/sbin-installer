# Coming From /usr/sbin/installer

If you administer Macs, you already know this tool. The command shape, the flag
names and the mental model are deliberately the same:

```bash
installer -pkg foo.pkg -target /
```

```powershell
installer --pkg foo.msi --target /
```

Single-dash forms work here too, so `installer -pkg foo.msi -target /` parses
identically. What differs is underneath: on macOS the payload is a CPIO archive
unpacked relative to a target volume with a bill of materials and a receipt; here
the real work is usually delegated to Windows Installer, and the concepts that
depend on a BOM have no counterpart.

## Flag mapping

| macOS flag | This tool | Notes |
|---|---|---|
| `-pkg <path>` | `--pkg <path>` | Also accepted positionally |
| `-target <device>` | `--target <device>` | `/` maps to `C:\`; see below |
| `-pkginfo` | `--pkginfo` | Different fields, same intent |
| `-dominfo` | `--dominfo` | Returns a fixed list of three domain names |
| `-volinfo` | `--volinfo` | Enumerates ready drives with free space and filesystem |
| `-query <flag>` | `--query <flag>` | Different key set — see [CLI Reference](CLI-Reference#query-keys) |
| `-verbose` | `--verbose` | Prints all collected log lines |
| `-verboseR` | `--verboseR` | Accepted; behaves like `--verbose` plus debug-level script output |
| `-dumplog` | `--dumplog` | Accepted; same effect as `--verboseR`. Does not write to stderr |
| `-plist` | `--plist` | Applies to `--pkginfo`, `--dominfo`, `--volinfo` |
| `-allowUntrusted` | `--allowUntrusted` | Accepted and ignored — nothing is verified in the first place |
| `-vers` | `--vers` | Prints `installer version <version>` |
| `-config` | `--config` | Prints parsed options as JSON, not plist |
| — | `--temp-dir <path>` | Windows-only addition, for `MAX_PATH` |

## Flags with no equivalent

| macOS flag | Status here |
|---|---|
| `-showChoicesXML` | Not implemented. There is no choices/distribution model — a package is one unit and there is nothing to select |
| `-showChoiceChangesXML` | Not implemented |
| `-applyChoiceChangesXML` | Not implemented |
| `-lang <ISO code>` | Not implemented. No localized package resources |
| `-listiso` | Not implemented |
| `-store` | Not implemented |
| `-file` | Not implemented |

A handful of these (`ShowChoicesXml`, `Language`, `ListIso`, `ConfigFile`) exist as
fields on the internal options object with no command-line option bound to them.
They are inert; do not expect them to appear by guessing at a flag name.

## Concept mapping

| macOS concept | Windows counterpart here |
|---|---|
| `.pkg` (flat XAR package) | `.msi` — the recommended format |
| `Distribution` XML, choices | No counterpart |
| `PackageInfo`, `Bom` | No counterpart. Files are copied, not bill-of-materials tracked |
| `preinstall` / `postinstall` scripts | Same names, PowerShell instead of shell, run in the same order |
| `-target /` | `--target /`, resolving to `C:\` |
| `-target /Volumes/Data` | `--target /Volumes/D` or `--target D`, resolving to `D:\` |
| `installer -pkginfo` restart behaviour | `--query RestartAction` (`.pkg` only) or the `Restart required:` line after a successful MSI install |
| Receipts in `/var/db/receipts` | **No counterpart.** See below |
| `pkgutil --pkgs`, `--forget`, `--files` | No counterpart. Use `Get-Package` / Programs and Features for MSI products only |
| `installer.log` in `/var/log` | `%ProgramData%\ManagedUtilities\logs\<yyyy-MM-dd>\sbin-installer.log`, with `events.jsonl` beside it |
| `munkipkg` | [cimipkg](https://github.com/windowsadmins/cimian-pkg) — the builder half of this pair |

## Receipts: the biggest difference

macOS records every package install in `/var/db/receipts`, which is what makes
`pkgutil --pkgs`, `--files` and `--forget` possible, and what lets Munki reason
about installed state.

`sbin-installer` has no receipts store at all. What you get instead:

| Format | Record of the install |
|---|---|
| `.msi` | The Windows Installer product registration — visible in Programs and Features, queryable through the Windows Installer API, removable with `msiexec /x` |
| `.nupkg` | Nothing beyond the tool's log line |
| `.pkg` | Nothing beyond the tool's log line |

This is the practical reason to prefer `.msi`: it is the only format where the
system itself knows the package is installed. If your management layer needs to
answer "is this installed and at what version", build MSIs.

## Scripts: what changes

| | macOS | Here |
|---|---|---|
| Language | Any interpreter with a shebang | PowerShell only |
| Interpreter | As declared | `pwsh.exe` 7 if found, else `powershell.exe` 5.1 |
| Execution policy | n/a | Always `-ExecutionPolicy Bypass` |
| Argument 1 | Full path to the package | Not passed |
| Argument 2 | Install destination | Not passed |
| Argument 3 | Destination volume | Not passed |
| Working directory | Package scripts directory | The extraction root, not `payload/` |
| Payload access | `$1`, `$2`, `$3` positional args | `$payloadRoot`, injected, plus four environment variables |
| Non-zero exit | Aborts the install | Aborts the install, and becomes the process exit code |

The positional-argument convention does not carry over. Rewrite

```bash
INSTALL_TARGET="$3"
```

as

```powershell
$source = Join-Path $payloadRoot 'MyApp'
```

## Behaviours that are genuinely different

**The payload copy is additive, never destructive.** macOS `installer` lays down a
payload relative to the target; here, a copy-type package's existing destination
files are inventoried before the copy and verified afterwards, nothing is deleted,
and two packages can share a destination safely. A file that disappears during the
install is reported as a warning.

**Prior versions are removed before, not during.** For MSIs, `sbin-installer` finds
other products with the same `UpgradeCode` (or the exact same `ProductName`) and
uninstalls them before installing the new one, without comparing versions. A
deliberate downgrade therefore installs — most-recent-install-wins, matching
cimipkg's supersede model rather than Windows Installer's version-gated one.

**Concurrent installs queue instead of failing.** Windows allows one MSI execute
sequence machine-wide. Rather than returning 1618, the tool waits on the
`Global\_MSIExecute` mutex for up to ten minutes.

**A reboot requirement is success, not failure.** Windows Installer error 3010 is
reported as a successful install with `Restart required: restart` and exit code 0.

**There is no elevation prompt.** macOS `installer` asks for authorization when it
needs it. Here, if elevation is needed and you do not have it, the tool stops
before doing anything and tells you to re-run elevated. It never partially installs
and never prompts.

## Quick translation table

```bash
installer -pkg MyApp.pkg -target /
installer -pkg MyApp.pkg -target / -verbose
installer -pkginfo -pkg MyApp.pkg
installer -query RestartAction -pkg MyApp.pkg
installer -volinfo
installer -vers
```

becomes

```powershell
installer --pkg MyApp.msi --target /
installer --pkg MyApp.msi --target / --verbose
installer --pkginfo --pkg MyApp.msi
installer --query RestartAction --pkg MyApp.pkg
installer --volinfo
installer --vers
```
