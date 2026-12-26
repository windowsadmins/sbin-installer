# FAQ

### Is this really the same thing as `/usr/sbin/installer`?

Same command shape, same flags, same mental model, different machinery. You can
type `installer --pkg foo.msi --target /` and it does what you expect. But there is
no bill of materials, no receipts, no distribution XML and no choices — and for
`.msi` packages the actual install is done by Windows Installer, not by this tool
copying files. The full mapping is on
[Coming From /usr/sbin/installer](Coming-From-usr-sbin-installer).

### Which format should I ship?

`.msi`. It is the only format that registers with the system, can be uninstalled,
can supersede a prior version, and can be gated by Windows Installer policy.
`.nupkg` works but has to guess where files go. `.pkg` is legacy and marked for
removal in the source.

### Where is the receipts database?

There isn't one. This is the single biggest difference from macOS. For `.msi`
installs, the Windows Installer product registration is the receipt — it shows in
Programs and Features and is queryable. For `.nupkg` and `.pkg`, nothing on the
machine records the install except the tool's log file. If your tooling needs to
answer "is this installed", ship MSIs.

### Do I need Chocolatey installed to install a `.nupkg`?

No. The tool extracts the archive itself and dot-sources an embedded shim that
provides a common subset of the Chocolatey helper functions —
`Install-ChocolateyPath`, `Install-ChocolateyPackage`, `Install-ChocolateyZipPackage`,
`Get-ChocolateyWebFile`, `Get-ChocolateyUnzip`, `Install-ChocolateyShortcut` and a
handful of utilities. Anything outside that list is undefined and the script will
fail on it. The full list is on [Package Format](Package-Format#scripts).

### Why did my `.nupkg` install "successfully" without installing anything?

Because a nuspec has no install location, the tool infers one from the payload. Any
`.msi` in the payload, or a file whose name contains `setup`, `install` or
`installer`, makes the package installer-type — meaning nothing is copied and the
scripts are expected to do the work. If there is no script that installs anything,
the run succeeds and achieves nothing. Check with `--pkginfo` before deploying.

### Does it need `msiexec.exe`?

No. MSI installs go through the Windows Installer API in-process via
WixToolset DTF. That is what makes progress callbacks, structured error codes and
the automatic verbose log possible without shelling out.

### Why does it uninstall the old version *before* installing the new one?

So the new package's files are written last. If the new install ran first and the
old product's uninstall ran second, the uninstall could remove files the new
version needs. The trade-off is that a failed install leaves the machine with
neither version — re-run it, and the conflict scan will find nothing to remove.

### Why is there no `REINSTALL` or repair pass?

The Windows Installer repair engine trips SecureRepair on managed clients and
aborts with 1603/1625. The tool always performs a plain install and lets the MSI's
own sequence handle scripts, payload overwrite and supersede. This is deliberate
and should not be "fixed".

### Why did it install an older version over a newer one?

Conflict removal does not compare versions. Any installed product sharing the
package's `UpgradeCode` is removed, then the package you supplied is installed —
most-recent-install-wins, matching cimipkg's supersede model rather than Windows
Installer's version-gated one. If you need a version floor, enforce it in your
orchestration or with a LaunchCondition in the MSI.

### Two of my packages fight over each other. Why?

They share an `UpgradeCode`, or their MSIs have exactly the same `ProductName`.
Both are treated as conflicts and one uninstalls the other. Give each package a
distinct `identifier` in `build-info.yaml` — cimipkg derives the `UpgradeCode`
deterministically from it. Note that a name *prefix* is explicitly not a conflict:
`MyApp` and `MyAppPrefs` coexist fine.

### Does `--allowUntrusted` do anything?

No. It is accepted so macOS-shaped command lines parse, but the tool performs no
signature verification to waive. See [Security Model](Security-Model).

### Are the GitHub releases signed?

No. Release binaries and MSIs are built unsigned by a public GitHub Actions
workflow, and every release's notes say so and include signing instructions. Sign
them with your own certificate before deploying inside an organization.

### How do I pass properties to an MSI?

You can't. The property string is fixed at
`REBOOT=ReallySuppress ALLUSERS=1 MSIRESTARTMANAGERCONTROL=Disable`. If you need
custom properties, use `msiexec` for that package.

### My script can't find the payload. Where is it?

In `$payloadRoot`. The working directory is the *extraction root*, not `payload/` —
that is deliberate, because holding a directory handle inside the temp tree
prevents cleanup. `$payloadRoot` is injected into `.pkg` scripts automatically, and
the same path is in `$env:payloadRoot`, `$env:payloadDir`, `$env:PAYLOAD_ROOT` and
`$env:PAYLOAD_DIR`.

### Which PowerShell runs my scripts?

PowerShell 7 when it can be found — `%ProgramFiles%\PowerShell\7\pwsh.exe`, then
`7-preview`, then `pwsh.exe` on `PATH`. Otherwise Windows PowerShell 5.1. Always
with `-ExecutionPolicy Bypass`. There is no way to force one or the other from the
command line; declare `#requires -Version 7.0` in the script if it matters.

### Can I uninstall a package with this tool?

No. There is no uninstall command. MSI uninstall logic exists internally and is
used to clear conflicting products, but it is not exposed. Use `msiexec /x` or your
management tool. `.nupkg` and `.pkg` installs cannot be uninstalled at all — there
is no record of what they installed.

### Does it reboot the machine?

Never. It passes `REBOOT=ReallySuppress` to Windows Installer. When a reboot is
needed it prints `Restart required:` and exits 0 — a Windows Installer 3010 is
treated as a successful install, not a failure. Acting on that is your
orchestration's job.

### It sits there doing nothing for minutes. Is it hung?

Probably waiting for Windows Installer. Only one MSI transaction can run
machine-wide, and rather than failing with 1618 the tool waits on the
`Global\_MSIExecute` mutex for up to ten minutes. Nothing is shown while it waits;
with `--verbose` the line `Windows Installer busy (another MSI transaction active) -
waiting before installing` appears after the install returns. To check while it
hangs, run `Get-Process msiexec`. The other possibility is a package script with no timeout — there is
no script timeout at all.

### Where are the logs?

In a directory named for the day:
`%ProgramData%\ManagedUtilities\logs\<yyyy-MM-dd>\sbin-installer.log`, with the
structured `events.jsonl` stream beside it, rolling at 5 MB across five generations
within that directory, and falling back to
`%LOCALAPPDATA%\sbin-installer\logs\<yyyy-MM-dd>\` when the shared directory is not
writable. Verbose Windows Installer logs go in the `sbin-installer` sub-directory of
the same day directory. Day directories older than 30 days are deleted whole, which
is what now retires the verbose logs too. Details on
[Configuration](Configuration#log-files).

### A 1603 tells me nothing. What now?

The tool already dug for you. On any Windows Installer failure it reads back the
verbose log and, with `--verbose`, prints the custom-action script output, any LaunchCondition text,
and the failing action with its `Return value 3`, under a
`--- failure diagnostics from MSI log ---` header. Without `--verbose` only the last
of those lines is shown, inside `Installation failed:`. It also appends the tail of the
cimipkg script log — `%ProgramData%\ManagedInstalls\logs\packages\<ProductName>\`
for current packages, the older flat `cimipkg-<ProductName>-Cimian<Phase>.log` at
the logs root for ones built before that change — which is the only place a cimipkg
custom action's actual script output lands. See
[Troubleshooting](Troubleshooting#msi-installation-failed-error-code-1603).

### What is the relationship to cimipkg?

cimipkg builds packages, `sbin-installer` installs them — the same split as
munkipkg and `/usr/sbin/installer` on macOS. They work independently: cimipkg MSIs
install fine with `msiexec`, and `sbin-installer` installs MSIs that cimipkg did
not build. Together they overlap harmlessly — when `sbin-installer` has already
removed a prior version, the MSI's own `RemoveExistingProducts` finds nothing to
do.

### Should I use it for third-party vendor MSIs?

You can, and it will work, but `msiexec` is usually the better answer. The upgrade
and conflict logic here is tuned for the conventions cimipkg embeds; on an arbitrary
vendor MSI, the display-name conflict scan is doing something the vendor did not
anticipate.
