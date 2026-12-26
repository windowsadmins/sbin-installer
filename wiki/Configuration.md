# Configuration

`sbin-installer` has no configuration file, no configuration registry key, and no
settings of its own. Everything is either a command-line option, a path convention,
or something read from the package. This page is the complete list of what the tool
reads from and writes to the machine.

## Log files

### Tool log

Every install appends into a directory named for the day. Utilities are invoked far too
often to justify a directory per run, so the day directory is the session, and
several utilities sharing the machine write into the same root.

| | |
|---|---|
| Primary path | `%ProgramData%\ManagedUtilities\logs\<yyyy-MM-dd>\sbin-installer.log` |
| Fallback path | `%LOCALAPPDATA%\sbin-installer\logs\<yyyy-MM-dd>\sbin-installer.log` |
| Structured stream | `events.jsonl` in the same day directory |
| Line format | `[yyyy-MM-dd HH:mm:ss] LEVEL message` in local time, level padded to five characters |
| Levels | `DEBUG`, `INFO`, `WARN`, `ERROR` |
| Encoding | UTF-8, no BOM |
| Rolls at | 5 MB |
| Generations kept | 5 — `sbin-installer.log.1` (newest) through `.5`, inside the day directory |
| Day directories kept | 30 |

The primary path is used when the directory can be created and the log file
appended to; a non-elevated user typically lands on the fallback. If
`%LOCALAPPDATA%` is also unavailable the log goes under `%TEMP%`. Log writing is
entirely exception-safe: a log that cannot be written never changes the tool's
behaviour or exit code.

The day is re-resolved on every entry, not once at startup, so a process still
running at midnight moves onto the new day directory rather than holding the one it
started in.

Multi-line messages are folded onto one line, with `\r\n` replaced by ` | `, so the
file stays one entry per line and is greppable.

The flat `%ProgramData%\ManagedUtilities\logs\sbin-installer.log` of the previous
layout is gone. Nothing writes there, and nothing reads it — unlike some sibling
tools, retention here does not sweep loose files left at the log root, so anything
already there stays until you remove it.

### Retention

Size rolling and day directories are two independent mechanisms and both are live.
Rolling bounds a single busy day; retention bounds history.

| | |
|---|---|
| Rolling | At 5 MB, within the day directory, five generations |
| Retention | Day directories whose name parses as `yyyy-MM-dd` and is older than 30 days are deleted whole, contents included |
| When | Once per process, on the first entry written |
| Failure behaviour | Best-effort. A directory another account owns is skipped silently. |

`events.jsonl` is never size-rolled; only the day directory bounds it. A directory
in the log root whose name is not a `yyyy-MM-dd` date is left alone.

### Structured event stream

Beside the text log, every entry is also written to `events.jsonl`: one JSON object
per line, in the field names the other managed tools use. Because several tools
share one day directory, each record names its tool, its process, and the invocation
that wrote it.

One record, wrapped here for reading but emitted on a single line:

```json
{"timestamp":"2026-09-04T09:14:22.417-07:00","level":"INFO","event_type":"message","tool":"sbin-installer","pid":"5284","invocation_id":"b81e4a92-73c5-4f0e-9a11-2d7c0f6e5b40","message":"Install finished: package=\"C:\\packages\\ExampleApp.msi\" success=True exit=0 restart=None message=\"Installed ExampleApp 2.4.0\""}
```

| Field | Value |
|---|---|
| `timestamp` | Local time, `yyyy-MM-ddTHH:mm:ss.fffzzz`, with the UTC offset |
| `level` | `DEBUG`, `INFO`, `WARN` or `ERROR`, unpadded |
| `event_type` | `error` when the level is `ERROR`, otherwise `message` |
| `tool` | Always `sbin-installer` |
| `pid` | Process id of the run |
| `invocation_id` | A GUID generated once per process |
| `message` | The same text as the line in `sbin-installer.log` |

Every field is present on every record and every value is a JSON string, `pid`
included. There is no `error` field: an exception produces an `ERROR` record naming
the exception type and message, followed by a `DEBUG` record carrying the full
exception text.

Pulling one run out of a day that holds many:

```powershell
Get-Content "C:\ProgramData\ManagedUtilities\logs\$(Get-Date -Format 'yyyy-MM-dd')\events.jsonl" |
  ConvertFrom-Json | Where-Object tool -eq 'sbin-installer' | Group-Object invocation_id
```

### Verbosity

There is no verbosity switch for the file log, and none is needed: it records
everything. Its minimum level is `Debug` and the tool never raises it, so `DEBUG`
entries are in the file whether or not you asked for them.

`--verbose`, `--verboseR` and `--dumplog` widen what is printed to the *console*.
The per-install Windows Installer verbose log below is written on every MSI install
regardless of any flag.

What gets recorded:

- an `INFO` line at the start of each install with the package path, target, and
  the state of the `verbose`, `verboseR`, `dumplog`, `allowUntrusted` and
  `tempDir` options
- an `INFO` or `ERROR` line at the end with success, exit code, restart action and
  message — every exit path is covered
- for MSI installs, the path of the verbose Windows Installer log with the product
  name and version
- MSI uninstall requests and outcomes
- how many stale verbose logs were pruned at startup

Reading the tail of today's log:

```powershell
Get-Content "C:\ProgramData\ManagedUtilities\logs\$(Get-Date -Format 'yyyy-MM-dd')\sbin-installer.log" -Tail 50
```

Searching the whole retained set needs the day segment in the glob:

```powershell
Select-String -Path 'C:\ProgramData\ManagedUtilities\logs\*\sbin-installer.log' -Pattern 'Install finished'
```

### Verbose Windows Installer logs

MSI installs write a full Windows Installer verbose log per install.

| | |
|---|---|
| Directory | `%ProgramData%\ManagedUtilities\logs\<yyyy-MM-dd>\sbin-installer\` |
| Filename | `cimian_msi_<msi file name>_<yyyyMMdd_HHmmss>.log` |
| Fallback directory | `%TEMP%` when the directory cannot be created |
| Retention | Day-directory retention, plus a bounded startup sweep |

The directory is a subdirectory of the tool log's *day* directory, so these logs
move with it. The startup sweep still runs — files older than 30 days, at most 500
per run — but since it only ever looks inside the current day's subdirectory it has
nothing to find in normal operation. What actually removes old verbose logs now is
the day directory being deleted whole at 30 days.

The log is enabled *before* conflicting products are removed, so the uninstall
activity from conflict cleanup lands in the same file as the install that followed
it. The path is printed as a `Log:` line (with `--verbose` only) and recorded in the
tool log.

### Custom-action script logs

Not written by this tool, but read by it. When an MSI install fails,
`sbin-installer` looks for these and appends their tails to its failure diagnostics
(printed only with `--verbose`):

Two layouts are checked for each of the three phases, current first, and the first
one that exists is read. Current cimipkg writes one directory per package:

```text
%ProgramData%\ManagedInstalls\logs\packages\<ProductName>\preinstall.log
%ProgramData%\ManagedInstalls\logs\packages\<ProductName>\postinstall.log
%ProgramData%\ManagedInstalls\logs\packages\<ProductName>\uninstall.log
```

The `Cimian` prefix is stripped from the custom-action name and what remains is
lowercased, so `CimianPostinstall` becomes `postinstall.log`.

Packages built before that change still write the flat name at the logs root, and it
is still checked as a fallback:

```text
%ProgramData%\ManagedInstalls\logs\cimipkg-<ProductName>-CimianPreinstall.log
%ProgramData%\ManagedInstalls\logs\cimipkg-<ProductName>-CimianPostinstall.log
%ProgramData%\ManagedInstalls\logs\cimipkg-<ProductName>-CimianUninstall.log
```

Both are live in the field, which is why both are read. The managing client
relocates stragglers into the current layout when it next runs.

`<ProductName>` is the MSI's `ProductName` property. In the directory name the
characters NTFS rejects — `\ / : * ? " < > |` — are each replaced with an
underscore, matching what cimipkg does when it creates the directory; in the flat
fallback name the property is used verbatim. These logs are produced by cimipkg's
custom actions; if your MSI came from elsewhere they will not exist and nothing is
appended.

## Registry keys read

| Key | Value | Purpose |
|---|---|---|
| `HKLM\SYSTEM\CurrentControlSet\Control\FileSystem` | `LongPathsEnabled` (DWORD) | When `1`, the pre-extraction `MAX_PATH` checks are skipped entirely |

No registry key is written. The executable is built `longPathAware`, so with
`LongPathsEnabled` set it can extract paths beyond 260 characters.

## Environment variables read

`sbin-installer` reads no environment variables of its own beyond the standard
Windows ones used to resolve paths (`%TEMP%`, `%ProgramData%`, `%LOCALAPPDATA%`,
`%ProgramFiles%`, the user profile directory).

## Environment variables visible to scripts

The parent process's entire environment is copied to every script it runs, plus the
following.

### `.pkg` scripts

| Variable | Value |
|---|---|
| `payloadRoot` | `<extraction dir>\payload` |
| `payloadDir` | `<extraction dir>\payload` |
| `PAYLOAD_ROOT` | `<extraction dir>\payload` |
| `PAYLOAD_DIR` | `<extraction dir>\payload` |

All four are the same path; the duplication exists so scripts written against any
of the conventions work. The directory is always set, whether or not it exists.

In addition, `$payloadRoot = $env:payloadRoot` is injected into the script text
itself, so a script can use the bare `$payloadRoot` variable without setting it up.
The injection goes after any leading `#Requires`, `[CmdletBinding(`, `param(` and
blank lines. Only the opening line of each is recognized, so a `param(` block that
spans several lines, or a comment ahead of `param()`, can leave the script broken.
Keep `param()` on one line with nothing but those items above it.

Because the script runs from a copy in `%TEMP%`, `$PSScriptRoot` points there, not
at `scripts\`. Use `$payloadRoot` to reach package files.

```powershell
$binary = Join-Path $payloadRoot 'tools\myapp.exe'
```

No `installLocation` variable is set. A copy-type script that needs the destination
must hard-code it or derive it, because by the time the post-install script runs
the files are already there.

### Chocolatey scripts

| Variable | Value |
|---|---|
| `ChocolateyPackageName` | The script's own filename without extension — i.e. `chocolateyInstall`, `chocolateyBeforeInstall` or `chocolateyBeforeModify`, **not** the package id |
| `ChocolateyPackageFolder` | The extraction directory |
| `ChocolateyPackageVersion` | The literal string `unknown` |

`ChocolateyPackageName` and `ChocolateyPackageVersion` are placeholders, not real
package metadata. A Chocolatey script that branches on either will not behave the
way it does under Chocolatey. Read the values you need from your own script instead.

## PowerShell interpreter selection

Checked in this order, first hit wins:

1. `%ProgramFiles%\PowerShell\7\pwsh.exe`
2. `%ProgramFiles%\PowerShell\7-preview\pwsh.exe`
3. `pwsh.exe`, if `where.exe` finds it on `PATH` within one second
4. `powershell.exe` (Windows PowerShell 5.1)

Scripts always run with `-ExecutionPolicy Bypass`, so machine execution policy does
not block a package. There is no option to force a particular interpreter; if a
script must have 5.1 semantics, declare that inside the script.

## Temporary directories

| Path | Set by |
|---|---|
| `%TEMP%\p_<32-hex-guid>` | Default extraction directory |
| `<--temp-dir>\p_<32-hex-guid>` | `--temp-dir` |
| `%TEMP%\sbin-wrapper-<guid>.ps1` | The `.pkg` script wrapper — always `%TEMP%`, not affected by `--temp-dir` |
| `%TEMP%\chocolatey-helpers-<guid>.ps1` | The extracted helper shim — always `%TEMP%` |

`--temp-dir` applies to installs only; `--pkginfo` and `--query` always use `%TEMP%`.
It is created if missing; if it cannot be created the tool warns and uses `%TEMP%`
instead. Its purpose is keeping extracted paths short:

```powershell
installer --pkg C:\packages\deeply-nested.nupkg --temp-dir C:\Temp
```

## What is not configurable

- Log paths, log size and generation count are compile-time constants.
- MSI install properties are fixed at
  `REBOOT=ReallySuppress ALLUSERS=1 MSIRESTARTMANAGERCONTROL=Disable`; there is no
  way to pass extra `PROPERTY=value` pairs on the command line.
- The Windows Installer busy-wait is fixed at 10 minutes with one retry.
- The verbose-log retention window is fixed at 30 days.
- Script timeouts do not exist. A script that hangs hangs the install.
