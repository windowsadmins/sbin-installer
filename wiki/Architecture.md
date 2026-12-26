# Architecture

`sbin-installer` is a single self-contained .NET executable with no service, no
scheduled task and no persistent state beyond its log file. Every run is one
process: parse arguments, dispatch to a handler, exit.

## Components

| Component | Responsibility |
|---|---|
| `Program` | Command-line definition and binding, mode dispatch, console output shaping |
| `PackageInstaller` | Extraction, metadata parsing, elevation check, payload copy, PowerShell script execution for `.nupkg` and `.pkg` |
| `MsiInstaller` | Everything `.msi`: property reads, conflict removal, install, uninstall, verbose logging, failure diagnostics |
| `FileLog` | Append-only, size-rolled text log shared verbatim across several small utilities |
| `BuildInfo` / `NuspecPackage` / `PackageInfo` | Metadata models and the copy-type vs installer-type decision |
| `chocolatey-helpers.ps1` | Embedded resource, dot-sourced ahead of Chocolatey scripts |

Third-party dependencies are `System.CommandLine` for parsing, `YamlDotNet` for
`build-info.yaml`, `Microsoft.Extensions.Logging` for the console logger, and
`WixToolset.Dtf.WindowsInstaller` for the Windows Installer API. There is no
dependency on `msiexec.exe`, WiX at runtime, or Chocolatey.

## Dispatch

```mermaid
flowchart TD
    A[installer.exe args] --> B[Parse options]
    B --> C{Mode}
    C -->|--vers / --config| Z[Print and exit]
    C -->|--dominfo / --volinfo| Z
    C -->|no package path| E[Error, exit 1]
    C -->|--pkginfo / --query| F[Read metadata and print; archives are extracted to temp, then deleted]
    C -->|default| G{Extension}
    G -->|.msi| H[MsiInstaller]
    G -->|.nupkg / .pkg| I[PackageInstaller]
```

Startup does one piece of housekeeping before any of this: verbose Windows
Installer logs older than 30 days are pruned, at most 500 per run, and any failure
there is swallowed.

## Archive install sequence (`.nupkg` and `.pkg`)

```mermaid
flowchart TD
    A[Extract to temp] --> B[Parse .nuspec or build-info.yaml]
    B --> C[Classify: copy-type or installer-type]
    C --> D{Elevation needed and not elevated?}
    D -->|yes| E[Abort, exit 1]
    D -->|no| F[Pre-script]
    F -->|non-zero| G[Abort with script exit code]
    F -->|zero| H{Copy-type?}
    H -->|yes| I[Inventory destination, copy payload, verify nothing vanished]
    H -->|no| J[Leave payload in temp]
    I --> K[Post-script]
    J --> K
    K -->|non-zero| G
    K -->|zero| L[Report success]
    E --> M[Delete temp]
    G --> M
    L --> M
```

### Extraction

The archive is opened as a ZIP first for validation. A `End of Central Directory`
failure is reported as a corrupt or incomplete package, with the file size, rather
than as a raw exception.

Extraction goes to `<temp>\p_<32-hex-guid>`, where `<temp>` is `%TEMP%` or the
`--temp-dir` you supplied. A custom temp directory that cannot be created falls
back to `%TEMP%` with a warning rather than failing. `--temp-dir` applies to installs
only; `--pkginfo` and `--query` always extract into `%TEMP%`.

Before extracting, entry paths are measured. If `LongPathsEnabled` is set in the
registry the check is skipped entirely (the executable is built `longPathAware`).
Otherwise, projected paths over 200 characters produce a warning and paths at or
over 260 produce an error listing the five longest offenders — the fix in both
cases is `--temp-dir C:\Temp`.

The temp directory is deleted on every exit path — success, a script that returned
non-zero, a blocked application, a copy error, an extraction failure, and after
`--pkginfo` / `--query`. The cleanup is in a `finally`, so no ordinary failure can
skip it, and a deletion that itself fails is logged as a warning and does not change
the exit code.

It used to be kept after a part-way failure, on the theory that the payload was
worth inspecting. That is no longer true, and the reason is worth knowing before you
consider putting it back: a package that unpacks and then fails is normally retried
on a schedule, and a multi-gigabyte payload left behind on each attempt fills the
volume — after which installs that would otherwise have worked start failing for
want of disk. To inspect a payload, unzip the package by hand into a directory of
your own — both `.nupkg` and `.pkg` are ZIP archives.

### Elevation decision

Elevation is only *required* when the tool can see it will need it:

| Situation | Elevation required |
|---|---|
| Copy-type package whose resolved destination starts with `C:\Program Files`, `C:\Windows`, `C:\ProgramData`, `C:\System`, or is exactly `C:\` | Yes |
| Installer-type or script-only package with any pre/post or Chocolatey script | Yes |
| Copy-type package installing elsewhere, with or without scripts | No |

The check is made before any work happens, so a non-elevated run either does the
whole install or does nothing at all. Detection is a Windows administrator role
check on the current token.

### Script execution

Scripts run as child processes with stdout and stderr redirected and read
asynchronously, both decoded as UTF-8, in a hidden window. The parent process's
full environment is copied to the child, plus the package-specific variables.

Interpreter selection, in order: `%ProgramFiles%\PowerShell\7\pwsh.exe`, then
`%ProgramFiles%\PowerShell\7-preview\pwsh.exe`, then `pwsh.exe` if `where.exe`
finds it on `PATH`, then `powershell.exe`. PowerShell 7 is preferred so that
`#requires -Version 7.0` scripts work.

`.pkg` scripts are not executed directly. The script is read, and
`$payloadRoot = $env:payloadRoot` is spliced in after any leading `#Requires`,
`[CmdletBinding(`, `param(` or blank lines, and the result is written to
`%TEMP%\sbin-wrapper-<guid>.ps1` and run with `-File`. If that rewrite fails for
any reason the original script is run directly instead. Chocolatey scripts skip the
wrapper and are run as `-Command "& { . <helpers>; . <script> }"` so the helper
shim is in scope.

The working directory for both is the extraction root, never `payload/` — holding a
directory handle inside the temp tree prevents cleanup right after the process
exits.

### Payload copy

Copy-type installs are additive and never delete. The destination is inventoried
first (recursively, skipping reparse points, system and hidden entries, ignoring
inaccessible paths — this is what keeps NTFS compatibility junctions from breaking
the scan), files are copied with overwrite, and the inventory is re-checked
afterwards. Anything that went missing is logged as an error and summarised as a
warning line, but does not fail the install.

## MSI install sequence

```mermaid
flowchart TD
    A[Normalize path to absolute] --> B[Read ProductName, Version, UpgradeCode, ProductCode]
    B --> C[Silent UI + verbose log enabled]
    C --> D[Find conflicts: same UpgradeCode, or exact same ProductName]
    D --> E[Uninstall each conflict]
    E --> F[Wait for Global\_MSIExecute to be free]
    F --> G[InstallProduct with REBOOT=ReallySuppress ALLUSERS=1]
    G -->|1618| H[Wait again, retry once]
    G -->|3010 or 1641| I[Success, restart required]
    G -->|other error| J[Mine the verbose log for diagnostics]
    G -->|ok| K[Success]
```

Several decisions here are deliberate and worth understanding before changing
anything:

**Conflicts are removed before the install, not after.** That way the new
package's files are written last and nothing an uninstall touched is left missing.

**A conflict that cannot be removed never aborts the install.** Removing a conflict
is best-effort work in service of the install; it must not be able to prevent the
install it exists to enable. Both a failed removal *result* and an exception thrown
out of the removal are caught, recorded as a `Warning: could not remove <product>`
line, and the install proceeds. The exception case is the one that was missing: only
`InstallerException` was caught, so anything else escaped to the outer handler and
failed the whole install as `Unexpected error during MSI installation`. A product
registered under an `UpgradeCode` while not actually installed threw
`This action is only valid for products that are currently installed`, and the
package could then never update on that machine again. The warning names the
exception type, because the message alone did not identify where it came from.

**There is never a `REINSTALL` / repair pass.** The repair engine trips Windows
SecureRepair on managed clients and aborts with 1603/1625. A plain install lets an
MSI run its own sequence — custom-action scripts, payload overwrite through
synthetic file versions, supersede through the Upgrade table.

**Conflict detection is self-sufficient and does not need the MSI to carry an
Upgrade table.** Two sources are used: every installed product sharing the
`UpgradeCode` (any version — there is no version comparison, so a deliberate
downgrade still installs), and every installed product whose `ProductName` is an
exact case-insensitive match. Prefix matches are explicitly *not* treated as
conflicts, because a display-name prefix is not a product identity. The exact
`ProductCode` being installed is always excluded, so re-running the same version is
left to the install's own maintenance instead of becoming an uninstall/reinstall.

**Installs are serialized machine-wide.** Windows Installer permits one execute
sequence at a time; starting anyway returns 1618. The tool probes the
`Global\_MSIExecute` mutex and waits up to 10 minutes, making a concurrent
management agent a queue rather than an error. If the mutex cannot be opened or
inspected the installer is treated as idle, so a permissions quirk never blocks an
install. A 1618 that arrives anyway (a race after the check) triggers one more wait
and one retry.

**3010 is success.** `ERROR_SUCCESS_REBOOT_REQUIRED`, like 1641, is reported as a successful
install with `RestartAction` set to `restart`, and the process exits 0.

### Failure diagnostics

A bare 1603 tells the caller nothing, so on any non-3010 Windows Installer error
the tool reads back the verbose log it just wrote and extracts:

- lines containing `CimianPreinstall`, `CimianPostinstall` or `CimianUninstall` —
  custom-action script output streamed in through `Session.Log`
- lines containing `pending Windows reboot`, which is how a LaunchCondition
  rejection surfaces its description
- every `Return value 3`, preceded by the most recent `Action start` line, which
  identifies the action that aborted the sequence

At most 40 lines are kept, and they are the *tail* — a failure is at the end of a
log, and an earlier version of this code spent its whole budget on custom actions
being scheduled at the start of the sequence.

The MSI log records that a custom action failed but never what the script said. So
the tool additionally appends the last 25 lines of the preinstall, postinstall and
uninstall script logs when they exist. Without that, a 1720 cannot be diagnosed
without getting onto the machine.

Two cimipkg layouts are live in the field, so each phase is resolved against both,
current layout first:

```text
%ProgramData%\ManagedInstalls\logs\packages\<ProductName>\postinstall.log
%ProgramData%\ManagedInstalls\logs\cimipkg-<ProductName>-CimianPostinstall.log
```

Current cimipkg writes one directory per package, naming the file after the custom
action with the `Cimian` prefix stripped and the remainder lowercased. The flat name
at the logs root is what packages built before that change still write; the managing
client relocates stragglers into the current layout when it next runs. Reading only
the flat name — which is what this used to do — finds nothing for any package built
by current cimipkg, so a failed custom action reported the line number it died on
and never the message it printed.

`ProductName` reaches a filesystem path here, and cimipkg substitutes an underscore
for each character NTFS rejects when it builds the directory, so the same
substitution is applied before the lookup. Without it a product with a slash or a
colon in its name never resolves.

## MSI uninstall

`MsiInstaller` can uninstall by product code, and does so when clearing conflicts.
It is not exposed on the command line. The path validates the braced-GUID format,
short-circuits when the product is already absent, waits on the same mutex, retries
once on 1618, treats 1605 (unknown product) as already removed, and treats 3010 as
success with a restart pending.

## Where state lives

| Path | Contents | Lifetime |
|---|---|---|
| `%ProgramData%\ManagedUtilities\logs\<yyyy-MM-dd>\sbin-installer.log` | One line per event, every run that day | Rolls at 5 MB, 5 generations; day directory removed at 30 days |
| `%ProgramData%\ManagedUtilities\logs\<yyyy-MM-dd>\events.jsonl` | The same entries as JSON, one object per line, shared with any sibling tool logging that day | Removed with the day directory at 30 days |
| `%ProgramData%\ManagedUtilities\logs\<yyyy-MM-dd>\sbin-installer\cimian_msi_*.log` | Verbose Windows Installer log, one per MSI install | Removed with the day directory at 30 days |
| `%TEMP%\p_<guid>` | Archive extraction | Deleted on every exit path, success or failure |
| `%TEMP%\sbin-wrapper-<guid>.ps1` | Rewritten `.pkg` script | Not cleaned up |
| `%TEMP%\chocolatey-helpers-<guid>.ps1` | Extracted helper shim | Not cleaned up |
| Windows Installer product registration | MSI installs only | Until uninstalled |

There is no receipts database. For `.nupkg` and `.pkg` installs, nothing on the
machine records that the package was installed except the log.

## Relationship to cimipkg

cimipkg is the builder, `sbin-installer` is the installer, and they are designed to
work independently as well as together. cimipkg-built MSIs carry their own Upgrade
table and their own custom actions; when `sbin-installer` has already removed the
prior version, that in-MSI `RemoveExistingProducts` simply finds nothing to do. The
overlap is harmless by design — neither tool assumes the other is present.
