# Troubleshooting

Start here for any failure:

```powershell
Get-Content "C:\ProgramData\ManagedUtilities\logs\$(Get-Date -Format 'yyyy-MM-dd')\sbin-installer.log" -Tail 50
```

The log lives in a directory named for the day. To look at a failure from an earlier
day, name that day instead, or search the retained set at once:

```powershell
Select-String -Path 'C:\ProgramData\ManagedUtilities\logs\*\sbin-installer.log' -Pattern 'Install finished'
```

Every install writes an `Install requested` line and a matching `Install finished` line
with the exit code, so the log answers "did it run, and what did it decide" without
reproducing the failure. For MSI failures the verbose Windows Installer log named
in the `MSI verbose log:` line is the next stop.

Raise the console detail with `--verbose`, which prints every log line the install
collected rather than the filtered subset:

```powershell
installer --pkg C:\packages\myapp.msi --target / --verbose
```

---

## This package requires administrator privileges

```text
This package requires administrator privileges for installing to C:\Program Files\MyApp.
Please run with elevation:
  sudo .\installer.exe --pkg "C:\packages\myapp.pkg"
```

**Cause.** The tool decided elevation was needed and the current token is not an
administrator. That decision is made when the resolved destination starts with
`C:\Program Files`, `C:\Windows`, `C:\ProgramData` or `C:\System`, is exactly
`C:\`, or when an installer-type or script-only package carries a script. A
copy-type package is judged by its destination alone, with or without scripts.

**Fix.** Run from an elevated shell. On Windows 11 22H2 and later `sudo` works; a
management agent running as SYSTEM is already elevated.

**Note.** The check happens before any work, so nothing was partially installed.
There is no prompt and no auto-elevation.

---

## Pre-install script failed / Post-install script failed

```text
Pre-install script failed: <script output>
```

**Cause.** The script exited non-zero. Its exit code becomes the installer's exit
code.

**What to check.**

- The script's combined stdout and stderr is in the `Installation failed:` message
  and in the tool log. `--verbose` adds nothing on a script failure.
- A pre-script failure means the payload was never copied. A post-script failure
  means it *was* — the copy is not rolled back.
- The extraction directory is deleted on every exit path, failures included, so the
  script and payload are **not** left on disk for you to inspect. To run the script
  by hand, unzip the package yourself into a directory of your own.

**Common causes in practice.**

| Symptom | Cause |
|---|---|
| `The term '...' is not recognized` in a Chocolatey script | The helper shim only provides a common subset of Chocolatey helpers. Anything else is undefined |
| Script works standalone, fails here | The working directory is the extraction root, not `payload/`. Use `$payloadRoot`, not a relative path |
| `#requires -Version 7.0` fails | PowerShell 7 was not found and the script ran under 5.1. Install PowerShell 7 |
| Script relies on `$env:ChocolateyPackageVersion` | That variable is set to the literal string `unknown`, and `ChocolateyPackageName` is the script's filename, not the package id |

---

## Payload missing / script cannot find its files

**Cause, most often.** The script is looking in the wrong place because the package
is installer-type rather than copy-type, or the other way round.

The rule for a `.pkg` is entirely `install_location` in `build-info.yaml`:

| `install_location` | Where the payload is when the post-script runs |
|---|---|
| set | Already copied to that location; also still in `$payloadRoot` |
| empty | Only in `$payloadRoot`, nothing was copied |

For a `.nupkg` there is no `install_location` and the destination is guessed from
the payload contents — a file whose name contains `setup`, `install` or `installer`,
or any `.msi`, makes the whole package installer-type and nothing is copied. That
heuristic is the usual reason a `.nupkg` "installs successfully" and leaves nothing
behind. Build an `.msi` instead if you need a guaranteed destination.

**Check what the tool decided** before installing:

```powershell
installer --pkginfo --pkg C:\packages\myapp.pkg
```

The `Install Location` and `Payload Files` lines tell you which mode you are in.

---

## Package file is corrupted or incomplete

```text
Package file is corrupted or incomplete:
  File: C:\packages\myapp.nupkg
  Size: 2.31 GB (2,480,323,072 bytes)
```

**Cause.** The ZIP central directory could not be read. This is an incomplete
download or file transfer, a disk write error during package creation, a failed
build, or storage corruption.

**Fix.** Re-transfer or rebuild the package. The size in the message is worth
comparing against the source — a truncated transfer is the usual answer.

---

## Package contains files that will exceed Windows MAX_PATH

```text
Package contains files that will exceed Windows MAX_PATH (260 chars) limit!
Longest path: 287 chars.
```

**Cause.** The extraction directory path plus the longest entry in the archive
exceeds 260 characters. A warning is issued above 200 characters; an error listing
the five longest paths above 260.

**Fix, either one.**

Extract somewhere shorter:

```powershell
installer --pkg C:\packages\myapp.nupkg --temp-dir C:\Temp
```

Or enable long paths machine-wide, after which the check is skipped entirely (the
executable is already `longPathAware`):

```powershell
Set-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem' -Name LongPathsEnabled -Value 1 -Type DWord
```

That change needs a reboot to take effect for all processes.

---

## MSI installation failed (Error code: 1603)

**Cause.** 1603 is Windows Installer's generic failure. The tool does not leave you
with just that — on any non-3010 error it reads back the verbose log it just wrote
and appends the lines that explain it.

**What to read.** Run with `--verbose`; without it only the last diagnostic line
appears, inside `Installation failed:`. In the verbose console output, read
everything after:

```text
--- failure diagnostics from MSI log ---
```

Those lines are: custom-action script output (`CimianPreinstall`,
`CimianPostinstall`, `CimianUninstall` markers), any LaunchCondition rejection
text, and the failing action with its `Return value 3`. The tail of each cimipkg
script log is appended after that, because the MSI log records only that a custom
action failed, never what the script said. Those are read from
`%ProgramData%\ManagedInstalls\logs\packages\<ProductName>\<phase>.log`, falling
back to the older flat
`%ProgramData%\ManagedInstalls\logs\cimipkg-<ProductName>-Cimian<Phase>.log` for
packages built before cimipkg moved to a directory per package.

If the diagnostics stop at a bare line-and-column report such as
`CimianPostinstall: PowerShell script exited 1 Line 107, Column 3` with nothing the
script printed, check that one of those two paths exists for the product. Older
builds of this tool read only the flat name and so found nothing for any package
built by current cimipkg.

The full log is at the path printed as `Log:` (with `--verbose` only) and recorded
in the tool log:

```powershell
Get-Content 'C:\ProgramData\ManagedUtilities\logs\2026-09-03\sbin-installer\cimian_msi_myapp_20260903_091402.log' -Tail 200
```

Search every retained verbose log for the point of failure directly:

```powershell
Select-String -Path 'C:\ProgramData\ManagedUtilities\logs\*\sbin-installer\cimian_msi_*.log' -Pattern 'Return value 3'
```

---

## Installation aborted with a pending Windows reboot message

**Cause.** The MSI carries a LaunchCondition that refuses to install while a reboot
is pending — a guard that cimipkg-built packages carry. The
condition's description is logged verbatim and is picked up by the diagnostics
extractor.

**Fix.** Reboot, then re-run. Check what is pending:

```powershell
Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending'
```

Note that `sbin-installer` itself passes `REBOOT=ReallySuppress`, so it will never
reboot the machine on its own.

---

## Windows Installer busy / error 1618

```text
Windows Installer busy (another MSI transaction active) - waiting before installing
```

This line and the 10-minute one below are printed only with `--verbose`, after the
install returns.

**Cause.** Windows permits one MSI execute sequence machine-wide. Another agent —
Windows Update, a management client, a user double-clicking an installer — holds
it.

**Behaviour.** This is normally not an error: the tool waits on the
`Global\_MSIExecute` mutex for up to 10 minutes, and if a 1618 arrives anyway from
a race it waits again and retries once. You only see exit code 1618 when both
attempts lost.

```text
Windows Installer still busy after 10 minutes; attempting install anyway
```

**Fix.** Re-run later, or find the holder:

```powershell
Get-Process msiexec -ErrorAction SilentlyContinue | Format-Table Id, StartTime, Path
```

---

## The previous version was uninstalled but the new one failed

**Cause.** Conflicting products are removed *before* the install, deliberately, so
the new package's files are written last. If the install then fails, the machine is
left with neither version.

**Fix.** Re-run the install. The conflict scan will now find nothing to remove and
go straight to installing. If it fails again, read the verbose log — the failure is
not the conflict logic.

---

## `Unexpected error during MSI installation`, and the log stops after `Removing N conflicting product(s)`

**Cause.** A removal threw. This was a real failure mode: the removal path caught
`InstallerException` and nothing else, so any other exception escaped and failed the
whole install under that generic message. The signature is that neither `Removed:`
nor `Warning: could not remove` (both printed only with `--verbose`) appears between
`Removing 1 conflicting product(s)` and the failure — the throw is inside the
uninstall, not in how its result was handled. It was seen on a product registered
under the MSI's `UpgradeCode` while not actually installed, which threw
`This action is only valid for products that are currently installed`; the package
could then never update on that machine again, failing identically on every new
version.

**Fix.** Upgrade `sbin-installer`. A failed conflict removal no longer aborts the
install, however it failed: the run now logs (printed only with `--verbose`)
`Warning: could not remove <product> (<ExceptionType>): <message>. Continuing with
the install.` and proceeds. If you still need the machine unstuck on an older build,
clear the stale registration by hand with `msiexec /x <ProductCode>` or by removing
the orphaned `UpgradeCode` entry, then re-run.

---

## An unrelated product was uninstalled

**Cause.** Conflict detection removes products sharing the MSI's `UpgradeCode`, and
products whose `ProductName` is an *exact* case-insensitive match. Two genuinely
different packages sharing an `UpgradeCode` or a display name will collide.

Prefix matches are explicitly not treated as conflicts — `MyApp` and `MyAppPrefs`
are safe. Exact duplicates are not.

**Fix.** Give each package a distinct `identifier` in `build-info.yaml`; cimipkg
derives the `UpgradeCode` deterministically from it. Check what a package will
match before shipping it:

```powershell
Get-CimInstance -ClassName Win32_Product | Where-Object Name -eq 'MyApp'
```

---

## A downgrade installed when it should have been blocked

**Cause.** Not a bug. Conflict removal does not compare versions — any other
version sharing the `UpgradeCode` is removed and the package you handed the tool is
installed. This is most-recent-install-wins, matching cimipkg's supersede model.

**Fix.** Gate the version in your orchestration layer, or add a LaunchCondition to
the MSI.

---

## Files went missing during the install

```text
WARNING: 3 pre-existing file(s) went missing during install!
```

This summary line is printed only with `--verbose`.

**Cause.** The destination is inventoried before a copy-type install and re-checked
afterwards. The copy itself never deletes, so something else did — a script in the
package, or another process.

**Fix.** This is a warning, not a failure; the install is reported as successful.
The individual paths are logged at error level. Look at the package's own scripts
first.

---

## Nothing was installed but the tool reported success

**Check, in order.**

1. Was it a `.nupkg` classified as installer-type by the filename heuristic, with
   no script to actually install anything? `--pkginfo` shows the payload count and
   which scripts exist.
2. Was `install_location` empty in a `.pkg` with no post-install script?
3. Did the post-install script exit 0 without doing its job? Its output is in the
   `--verbose` output and, for MSI custom actions, in the cimipkg script log.

---

## Version reported by --vers is not the release version

**Cause.** `--vers` prints the assembly version when it looks like a
`YYYY.MM.DD.HHMM` timestamp, and otherwise falls back to the *current* date and
time formatted the same way. A locally built binary without an explicit `-Version`
gets a build-time timestamp; a development build with the default `1.0.0.0`
assembly version will print the current time instead.

**Fix.** Nothing to fix — check the release you downloaded, or build with
`-Version`.

---

## Temporary directories accumulating

The extraction directory (`p_*`) is deleted on every exit path, so it should not
accumulate at all. If you find them piling up, they are from a build before that
change, or from a run that was killed outright — cleanup is in a `finally`, which a
process termination does not run.

```powershell
Get-ChildItem $env:TEMP -Filter 'p_*' -Directory | Where-Object LastWriteTime -lt (Get-Date).AddDays(-7)
```

The `.pkg` script wrapper (`sbin-wrapper-*.ps1`) and the extracted Chocolatey helper
shim (`chocolatey-helpers-*.ps1`) genuinely are never cleaned up. They are small, but
there is one per run.

```powershell
Get-ChildItem $env:TEMP -Filter 'sbin-wrapper-*.ps1' | Where-Object LastWriteTime -lt (Get-Date).AddDays(-7)
```

The tool's own logs self-manage: day directories under
`C:\ProgramData\ManagedUtilities\logs` are deleted whole once they are more than 30
days old, which takes the verbose MSI logs nested inside them with it.

---

## Log file is not where the documentation says

Two things move it. First, the day: the log is at
`%ProgramData%\ManagedUtilities\logs\<yyyy-MM-dd>\sbin-installer.log`, not directly
under `logs\`, so a path or a glob written against the root finds nothing. Second,
the account: the shared location is used only when that directory can be created and
the log appended to. A non-elevated run typically cannot, and falls back to
`%LOCALAPPDATA%\sbin-installer\logs\<yyyy-MM-dd>\sbin-installer.log`, or `%TEMP%` if
even that is unavailable. Verbose MSI logs fall back to `%TEMP%` on the same
principle — a logging problem never blocks an install.

A process that was already running at midnight re-resolves the day on every entry,
so its later lines are in the *next* day's directory, not the one it started in.
