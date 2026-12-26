# Security Model

This page states plainly what `sbin-installer` does and does not enforce. Read it
before deciding where packages come from.

## Signature verification: none

`sbin-installer` performs **no signature verification** on any package, in any
format. It does not check Authenticode signatures, does not check certificate
chains, does not check publisher identity, and does not compare hashes.

`--allowUntrusted` exists because macOS `/usr/sbin/installer` has it, and accepting
the flag lets a command line written for macOS parse here. It waives nothing,
because nothing is enforced. Passing it and omitting it produce identical
behaviour.

The one place a signature is checked is outside this tool: Windows Installer
applies its own policy to an MSI, so a machine configured to require signed MSIs
still enforces that. Nothing in `sbin-installer` weakens or bypasses it.

**What this means in practice.** Anything that can hand `installer.exe` a file path
can execute arbitrary code as whatever user the tool is running as — usually
SYSTEM or an administrator. Control the package source: a trusted internal
distribution point, transport you trust, and an integrity check performed by
whatever hands the file over. Do not point it at a path a standard user can write.

## Elevation

The tool never prompts, never self-elevates, and never partially installs for want
of privileges. It decides up front whether elevation is required and, if it is
required and not held, stops before doing any work and exits 1.

Elevation is considered required when:

| Condition | |
|---|---|
| A copy-type package's resolved destination begins with `C:\Program Files`, `C:\Windows`, `C:\ProgramData` or `C:\System`, or is exactly `C:\` | |
| An installer-type or script-only package carries a `preinstall`, `postinstall`, `chocolateyBeforeModify`, `chocolateyBeforeInstall` or `chocolateyInstall` script | Regardless of what the script does |

Detection is a Windows administrator role check against the current process token.

Two consequences worth noting. First, a copy-type package installing into a
user-writable location runs unelevated, scripts included — the files are copied and
the scripts run, which means an unprivileged install is still an install. Second, the destination
check is a prefix match on a fixed list of paths; an install into some other
protected location is not detected in advance and will simply fail on an access
error mid-copy.

MSI installs always go through Windows Installer with `ALLUSERS=1`, which is a
per-machine install and requires elevation in its own right.

## Script execution

Package scripts run as child processes of `installer.exe`, with the same privileges
`installer.exe` holds, and always with `-ExecutionPolicy Bypass`.

Bypass is deliberate — a package that only works on machines with a permissive
execution policy is not deployable — but it means machine execution policy is not a
control here. The control is the trust you place in the package.

Other properties of the script sandbox, such as it is:

| | |
|---|---|
| Interpreter | PowerShell 7 when found, else Windows PowerShell 5.1 |
| Window | Hidden, output redirected and captured |
| Environment | The full parent environment is copied to the child, plus payload variables |
| Timeout | None. A hanging script hangs the install indefinitely |
| Isolation | None. Same user, same session, same machine state |
| Script integrity | Not checked. `.pkg` scripts are additionally *rewritten* before execution to inject `$payloadRoot` |

That rewrite is worth understanding: the script text is read, a variable assignment
is spliced in after any leading `#Requires` / `[CmdletBinding(` / `param(` / blank
lines, and the result is written to `%TEMP%\sbin-wrapper-<guid>.ps1` and executed
from there. So the file that runs is not byte-identical to the file in the package,
and it is written to a directory that may be broadly writable. If a script's
integrity matters to you, ship it as an MSI custom action instead.

## Temporary files

Archive packages are extracted to `%TEMP%\p_<guid>` (or under `--temp-dir`) with
no permission hardening beyond what the directory already has. The extraction
directory is deleted on **every** exit path, success or failure, from a `finally`.
Package contents therefore do not persist on disk after a failed install, as they
once did. A killed process is the exception: a termination does not run the
`finally`, so the tree survives until something else removes it.

The Chocolatey helper shim and the rewritten `.pkg` script wrapper are also written
into `%TEMP%` and are never cleaned up.

When the tool runs as SYSTEM, `%TEMP%` is the system temp directory, not a
user-writable one. When it runs as an administrator, it is that user's temp
directory. Either way, treat "what is in `%TEMP%` after an install" as
non-confidential and non-persistent.

## What is written to the machine

| Written | Where |
|---|---|
| Log entries, including the full package path and options | `%ProgramData%\ManagedUtilities\logs\<yyyy-MM-dd>\sbin-installer.log`, or the per-user fallback |
| The same entries as JSON, in a stream shared with any sibling tool logging that day | `%ProgramData%\ManagedUtilities\logs\<yyyy-MM-dd>\events.jsonl` |
| Verbose Windows Installer logs, including custom-action script output | `%ProgramData%\ManagedUtilities\logs\<yyyy-MM-dd>\sbin-installer\` |
| Extracted package contents | `%TEMP%` or `--temp-dir` |
| Payload files | The package's install location |
| MSI product registration | Windows Installer, for `.msi` only |

Nothing is sent off the machine. The tool makes no network requests of its own —
though a package script certainly can, and `Get-ChocolateyWebFile` in the helper
shim exists precisely to download. It accepts `-Checksum` and `-ChecksumType` and
never verifies them, so a script that needs an integrity check has to compare the
hash itself.

Be aware that the log records package paths verbatim and the verbose MSI log
records custom-action script output verbatim. If a script echoes a secret, it lands
in a log file that is readable by any local user under `%ProgramData%`. The same
applies to a failed `.nupkg` or `.pkg` script: its full stdout and stderr are
written to the tool log and `events.jsonl` as part of the `Install finished` message.

## Uninstall and destructive behaviour

The payload copy is strictly additive: files are overwritten, never deleted. The
destination is inventoried before the copy and re-checked after, and anything that
vanished is reported. This is a safety property worth relying on — two packages can
share an install location without either erasing the other.

The one destructive operation the tool performs on its own initiative is MSI
conflict removal: before installing an MSI it uninstalls every product sharing the
package's `UpgradeCode`, and every product whose `ProductName` matches exactly. No
version comparison is made, so this will remove a *newer* installed version if you
hand it an older package. Prefix matches are deliberately excluded, so `MyApp` does
not match `MyAppPrefs`.

If two unrelated packages share an `UpgradeCode` or a display name, installing one
removes the other. Since cimipkg derives the `UpgradeCode` deterministically from
`product.identifier`, distinct identifiers are what keeps packages from colliding.

## Recommendations

- Distribute `.msi`. It is the only format that registers with the system, the only
  one Windows Installer policy can gate, and the only one that can be uninstalled.
- Sign the release binaries with your own certificate before deploying them —
  upstream releases are unsigned, by design.
- Serve packages from a distribution point that only administrators can write to,
  over transport you trust.
- Give every package a unique `identifier` so `UpgradeCode` collisions cannot
  happen.
- Do not echo secrets from package scripts.
- Treat `installer.exe` as an arbitrary-code-execution primitive when deciding who
  may invoke it and with what arguments.
