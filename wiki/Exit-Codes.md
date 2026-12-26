# Exit Codes

`installer.exe` exits 0 on success. On failure it exits with the code carried by
the install result, which is one of three things: a fixed `1`, the exit code of a
package script, or a Windows Installer error code passed through unchanged.

There is no separate namespace of tool-specific error codes. Anything above 1000
came from Windows Installer, not from `sbin-installer`.

## Tool exit codes

| Code | Meaning |
|---|---|
| `0` | Success. Also returned for an install that requires a reboot, and for all informational modes (`--vers`, `--config`, `--pkginfo`, `--query`, `--dominfo`, `--volinfo`) |
| `1` | Any failure that is not a script exit code or a Windows Installer error |
| `<script exit code>` | A `preinstall`, `postinstall` or Chocolatey script exited non-zero; that code is the process exit code, except `3010` and `1641` from a Chocolatey script, which count as success |
| `<MSI error code>` | Windows Installer raised an error; see the table below |

`--help` and argument parse errors are handled by the command-line parser and exit
with its own convention (0 for help, 1 for a parse error).

### What produces exit code 1

| Situation | Message |
|---|---|
| No package path given | `Package path is required. Use --pkg <pathToPackage>` |
| Unsupported extension | `Unsupported package type: <ext>` |
| Package file missing | `Package file not found: <path>` |
| Corrupt or truncated archive | `Package file is corrupted or incomplete:` with size and likely causes |
| Elevation required but not held | `This package requires administrator privileges for ...` |
| `--pkginfo` or `--query` failed to read the package | `Failed to read package information` / `Query failed` |
| Invalid MSI path | `Invalid MSI path '<path>': ...` |
| MSI file missing | `MSI file not found: <path>` |
| Any non-Windows-Installer exception during an MSI install | `Installation failed: <message>` |
| Unhandled exception anywhere | `Unhandled exception occurred` |

## Script exit codes

A package script's exit code is propagated verbatim. This is the mechanism to use
when wrapping a vendor installer:

```powershell
$p = Start-Process -FilePath (Join-Path $payloadRoot 'setup.exe') -ArgumentList '/S' -Wait -PassThru
exit $p.ExitCode
```

A vendor installer that returns 3010 through a script is **not** translated to
success from a `preinstall` or `postinstall` script. It is from a Chocolatey script,
where 3010 and 1641 count as success and the pending restart is only noted in the
log. In the other scripts, handle it if you want it treated as success:

```powershell
$p = Start-Process -FilePath (Join-Path $payloadRoot 'setup.exe') -ArgumentList '/S' -Wait -PassThru
if ($p.ExitCode -eq 3010) { exit 0 }
exit $p.ExitCode
```

The pre-script runs before the payload copy, so a non-zero pre-script exit leaves
the destination untouched. A non-zero post-script exit leaves the payload already
copied — the copy is not rolled back.

## Windows Installer error codes

For `.msi` packages, an error raised by the Windows Installer API becomes the exit
code directly, with two exceptions that are mapped to success. These are standard
Windows Installer codes; the ones handled specially or seen most often:

| Code | Name | Handling |
|---|---|---|
| `0` | `ERROR_SUCCESS` | Success |
| `1602` | `ERROR_INSTALL_USEREXIT` | Passed through |
| `1603` | `ERROR_INSTALL_FAILURE` | Passed through, with diagnostics extracted from the verbose log |
| `1605` | `ERROR_UNKNOWN_PRODUCT` | On uninstall, treated as already removed and reported as success |
| `1618` | `ERROR_INSTALL_ALREADY_RUNNING` | Waits for the other transaction and retries once; only passed through if the retry also fails |
| `1619` | `ERROR_INSTALL_PACKAGE_OPEN_FAILED` | Passed through |
| `1620` | `ERROR_INSTALL_PACKAGE_INVALID` | Passed through |
| `1625` | `ERROR_INSTALL_PACKAGE_REJECTED` | Passed through. Usually a policy or SecureRepair rejection |
| `1638` | `ERROR_PRODUCT_VERSION` | Passed through |
| `3010` | `ERROR_SUCCESS_REBOOT_REQUIRED` | **Mapped to success, exit 0**, with `Restart required: restart` printed |
| `1641` | `ERROR_SUCCESS_REBOOT_INITIATED` | Treated the same as `3010` |

Any other Windows Installer error not listed here is passed through unchanged.

## Restart signalling

There are two independent restart signals and they do not share a mechanism:

| Source | How it surfaces |
|---|---|
| `.msi` returning 3010 or 1641 | `Restart required: restart` printed, exit 0, `restart=restart` in the log |
| `.pkg` with `restart_action` set in `build-info.yaml` | `Restart required: <value>` printed after a successful install, exit 0. Also readable up front with `--query RestartAction` |

`.nupkg` packages never report a restart action.

Neither signal reboots the machine, and neither is written anywhere a management
tool can find later except the tool log. If your orchestration needs a reboot
signal, check the printed line or the log entry.

## Reading the outcome from the log

Every install writes a terminal line with the exit code, whichever path it took:

```powershell
Select-String -Path 'C:\ProgramData\ManagedUtilities\logs\*\sbin-installer.log' -Pattern 'Install finished' | Select-Object -Last 10
```

The extra path segment is the day directory the log now lives in. The same outcome
is in `events.jsonl` beside it, where the exit code can be read without parsing the
line:

```powershell
Get-ChildItem 'C:\ProgramData\ManagedUtilities\logs\*\events.jsonl' | Get-Content |
  ConvertFrom-Json | Where-Object { $_.tool -eq 'sbin-installer' -and $_.message -like 'Install finished*' }
```

The line format is:

```text
[2026-09-03 09:14:02] INFO  Install finished: package="C:\packages\myapp.msi" success=True exit=0 restart=None message="Installed MyApp 1.4.0"
```

An `ERROR`-level line with the same shape is written when the install failed, so a
grep for `Install finished` finds every outcome regardless of result.

## Scripting against exit codes

```powershell
installer --pkg C:\packages\myapp.msi --target /
switch ($LASTEXITCODE) {
    0       { 'installed' }
    1       { 'installer error - check the tool log' }
    1618    { 'another install held the machine for over 10 minutes' }
    default { "windows installer error $LASTEXITCODE" }
}
```

Do not treat a non-zero code below 1000 as a Windows Installer code — it is far
more likely to be a package script's own exit code.
