# CLI Reference

The executable is `installer.exe`. There are no subcommands — the tool takes one
package and a set of options, in the shape of macOS `/usr/sbin/installer`.

```text
installer [<package>] [options]
```

## Package argument

The package can be given either positionally or with `--pkg`. Both are accepted;
the positional argument wins when both are present.

```powershell
installer C:\packages\myapp.msi
```

```powershell
installer --pkg C:\packages\myapp.msi
```

The extension decides how the file is handled, and nothing else does:

| Extension | Handler |
|---|---|
| `.msi` | Windows Installer API (DTF), in-process |
| `.nupkg` | ZIP extract + Chocolatey-style scripts |
| `.pkg` | ZIP extract + `scripts/` + `payload/` (legacy) |

Any other extension raises `Unsupported package type: <ext>` and the tool exits 1.

## Options

Every option accepts both the single-dash macOS form and the GNU double-dash form
(`-verbose` and `--verbose` are the same option).

| Option | Type | Default | Description |
|---|---|---|---|
| `--pkg`, `-pkg <path>` | string | — | Path to the `.msi`, `.nupkg` or `.pkg` file. Alternative to the positional argument. |
| `--target`, `-target <device>` | string | `\` | Target root for the install. See [Target resolution](#target-resolution). |
| `--pkginfo`, `-pkginfo` | flag | off | Print package metadata and exit without installing. |
| `--dominfo`, `-dominfo` | flag | off | Print the domains that can be installed into and exit. |
| `--volinfo`, `-volinfo` | flag | off | Print the ready volumes with free space and filesystem, and exit. |
| `--query`, `-query <flag>` | string | — | Print one metadata value and exit. See [Query keys](#query-keys). |
| `--verbose`, `-verbose` | flag | off | Print every log line the install produced instead of the filtered set. |
| `--verboseR`, `-verboseR` | flag | off | As `--verbose`, and additionally routes script stdout/stderr through the debug logger. |
| `--dumplog`, `-dumplog` | flag | off | Same effect as `--verboseR` in this implementation. |
| `--plist`, `-plist` | flag | off | Render `--pkginfo`, `--dominfo` and `--volinfo` output as an XML plist. |
| `--allowUntrusted`, `-allowUntrusted` | flag | off | Accepted for macOS compatibility. No signature check is performed either way — see [Security Model](Security-Model). |
| `--vers`, `-vers` | flag | off | Print `installer version <version>` and exit. |
| `--config`, `-config` | flag | off | Print the parsed options as indented JSON and exit. |
| `--temp-dir`, `-tempdir <path>` | string | `%TEMP%` | Directory to extract `.nupkg`/`.pkg` into. Use a short path to stay under `MAX_PATH`. Applies to installs only; `--pkginfo` and `--query` always use `%TEMP%`. Ignored for `.msi`. |
| `--help`, `-h`, `-?` | flag | — | Built-in help from the command-line parser. |

Options that are parsed but have no wired behaviour are documented under
[No equivalent](Coming-From-usr-sbin-installer#flags-with-no-equivalent).

### Order of precedence

Only one mode runs per invocation, checked in this order. The first match wins and
the process exits:

1. `--vers`
2. `--config`
3. `--dominfo`
4. `--volinfo`
5. (a package path is required from here on; without one the tool exits 1)
6. `--pkginfo`
7. `--query <flag>`
8. install

## Target resolution

`--target` is the *root* to install onto, exactly as on macOS — it is not the
application directory. The actual destination comes from the package metadata
(`install_location` for `.pkg`, the MSI directory table for `.msi`). When the
package's install location is an absolute path, the target root is not consulted at
all; when it is relative, it is joined onto the resolved root.

| `--target` value | Resolves to |
|---|---|
| `/` or `\` | `C:\` |
| `CurrentUserHomeDirectory` | The current user's profile directory |
| `/Volumes/D` | `D:\` |
| `D` (a single letter) | `D:\` |
| anything else | The absolute form of the path given |

```powershell
installer --pkg C:\packages\myapp.pkg --target D
```

## Query keys

`--query` prints one value and nothing else, which makes it usable in scripts.
Keys are matched case-insensitively.

| Key | `.msi` source | `.pkg` source (`build-info.yaml`) | `.nupkg` source |
|---|---|---|---|
| `RestartAction` | always `None` | `restart_action` | always `None` |
| `name` | `ProductName` | `name` | `.nuspec` `title`, else `id` |
| `version` | `ProductVersion` | `version` | `.nuspec` `version` |
| `description` | `ARPCOMMENTS` | `description` | `.nuspec` `description` |
| `author` | `Manufacturer` | `author` | `.nuspec` `authors` |
| `license` | empty | `license` | `.nuspec` `license`, else `licenseUrl` |
| `id` | `ProductCode` | `name` | `.nuspec` `id` |
| `packagetype` | `Msi` | `Pkg` | `Nupkg` |

The `.pkg` values are also read from the [`product:` block](Package-Format#build-infoyaml-keys).

An unrecognised key prints `Unknown query flag: <flag>` and exits 0.

```powershell
installer --query version --pkg C:\packages\myapp.nupkg
```

For `.nupkg` and `.pkg`, name and version fall back to the filename when the metadata is absent: a trailing
`-v1.2.3`-style suffix is stripped for the name, and the first dotted numeric run in
the filename is used as the version.

## Information output

### `--pkginfo`

Prints package type, name, version and description, then format-specific fields —
for `.nupkg` the nuspec id, authors, owners, project URL, license, tags, copyright
and dependency count; for `.pkg` the author, install location, target and restart
action. Both end with the payload file count and which scripts were found. For `.msi`
it prints the name, version, description, author, product code and upgrade code from
the `Property` table.

```powershell
installer --pkginfo --pkg C:\packages\myapp.nupkg
```

Adding `--plist` emits an XML plist dictionary with `Name`, `Version`,
`Description`, `PackageType` and either `RestartAction` (`.pkg`) or `Authors` and
`Id` (`.nupkg` and `.msi`).

### `--dominfo`

Prints a fixed list of install domains, present for macOS parity:

```text
Domains available for installation:
  LocalSystem
  CurrentUserHomeDirectory
  AdminTools
```

### `--volinfo`

Enumerates every ready drive with free space, total size and filesystem.

```powershell
installer --volinfo
```

### `--config`

Prints the parsed option set as JSON. Useful when a wrapper script is building the
argument list and you want to see what actually got bound.

```powershell
installer --config --pkg C:\packages\myapp.msi --target D --verbose
```

## Verbosity

By default the install prints a filtered subset of its log: the `Package:` line,
`Script:` lines, `Files:` lines, the copy-type `Mode:` line, and any line
containing `completed successfully` or `failed`.

`--verbose`, `--verboseR` and `--dumplog` each cause every collected log line to be
printed. `--verboseR` and `--dumplog` additionally send script stdout and stderr to
the debug logger; note that the console logger is configured at `Warning` level, so
those debug lines are not visible on the console. The durable record of the run is
always the file log, described in [Configuration](Configuration).

```powershell
installer --pkg C:\packages\myapp.msi --target / --verbose
```

## Exit codes

`0` on success. On failure the process exits with the code in the install result —
a failing script's own exit code, a Windows Installer error code, or `1`. The full
table is on [Exit Codes](Exit-Codes).

## Not present

- No `uninstall` command. MSI uninstall logic exists in the codebase and is used
  internally to clear conflicting products, but it is not exposed on the command
  line. Remove MSI products with `msiexec /x` or your management tool.
- No `--forget` / receipt management: there is no receipts database.
- No `--showChoicesXML`, `--applyChoiceChangesXML`, `--lang`, `--listiso`.
