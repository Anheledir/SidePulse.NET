# SidePulse.NET

An unofficial .NET companion for SidePulse, with a Spectre.Console terminal interface.

**Latest CLI release:** [0.1.0-beta.3](https://github.com/Anheledir/SidePulse.NET/releases/tag/v0.1.0-beta.3).
**.NET library:** [SidePulse.NET 0.1.0-preview.1 on NuGet](https://www.nuget.org/packages/SidePulse.NET/0.1.0-preview.1).

The command is **`spn`**. See [Beta 3 release notes](docs/releases/0.1.0-beta.3.md)
and [per-user installation/PATH](docs/wiki/Installation.md).

Start with [Getting started](docs/wiki/Getting-Started.md) for build, USB, phone delivery and Copilot CLI instructions.

SidePulse.NET brings the SidePulse workflow to Windows, macOS and Linux:
pair a phone or connect a USB device, enable an agent integration, and see when
an agent is working, waiting for input or finished.

## Preview functionality

- Persistent interactive session, repeatable Send state, action palette, script-command copy/export and plain/quiet/JSON output.
- Copilot CLI, Codex, Claude Code, Kiro CLI V3 hooks and an OpenCode plugin with shared status aggregation.
- Writable USB/SD LED output, iPhone linking and native protected credentials.
- Dot/Pro animation simulation, custom editor, upstream patterns and state profiles.
- Host lifecycle, bounded logs, diagnostics and phone aliases.
- Six self-contained platform/architecture packages and verified-update commands.

The baseline is **C# / .NET 10 LTS**, **Spectre.Console** and
**Spectre.Console.Cli**. Windows, macOS and Linux are supported by the preview;
see the [platform matrix](docs/wiki/Platforms.md) for native credential requirements
and architecture-specific validation. Download the matching [published archive](https://github.com/Anheledir/SidePulse.NET/releases) and run `spn setup` to configure the CLI.

Home shows a live host summary. The current source adds serial-based device
aliases, target inspection and a five-second hold for manual output. Physical firmware validation, real provider
sessions, Python migration and remote relay remain open. See the
[architecture and QA review](docs/reviews/pr-12.md) and [open issues](https://github.com/Anheledir/SidePulse.NET/issues).

## Documentation

Read the published [project wiki](https://github.com/Anheledir/SidePulse.NET/wiki).
The editable source of truth lives in [docs/wiki](docs/wiki/Home.md).

- [Product concept](docs/wiki/Product-Concept.md)
- [Architecture](docs/wiki/Architecture.md)
- [Terminal experience](docs/wiki/Terminal-Experience.md)
- [Upstream compatibility inventory](docs/wiki/Compatibility.md)
- [Copilot integration](docs/wiki/Copilot-CLI.md)
- [Roadmap and acceptance criteria](docs/wiki/Roadmap.md)
- [Repository and automation setup](docs/wiki/Project-Setup.md)
- [Security policy](SECURITY.md) and [observed/desired repository settings](docs/repository-settings.md)

## Original project and attribution

This project ports selected functionality from
[**inteliwear/sidepulse**](https://github.com/inteliwear/sidepulse), created by
**Peter Kuhar / InteliWEAR**, and the [SidePulse hardware](https://sidepulse.io/).
It is independently maintained and is not an official InteliWEAR product.

The reference baseline is upstream commit
[`ffb1d3c2f3eed3b7e80e32d7876a7e1d67bd5dfb`](https://github.com/inteliwear/sidepulse/commit/ffb1d3c2f3eed3b7e80e32d7876a7e1d67bd5dfb),
checked on 2026-10-23. Upstream is MIT licensed. See [NOTICE.md](NOTICE.md) and
the retained [upstream license](third-party/inteliwear-sidepulse/LICENSE).
Status LED profiles and protocol behavior are adapted from this baseline; see the provenance notice.

## Development

```shell
dotnet build -c Release
dotnet test -c Release
dotnet run --project src/SidePulse.Cli -- dashboard
```


The solution contains a portable core, a Spectre.Console CLI and behavioral tests.
Command groups include `devices`, `state`, `write`, `dashboard`, `host`, `agents`,
`link`, `animations`, `profiles`, `about`, `docs` and `update`. Use `--help` for
subcommands and `--dry-run` where supported before changing files or sending a program.
The command name `spn` coexists with the existing Python port.

QR pairing and protected token storage use DPAPI on Windows, Keychain on macOS
and Secret Service on Linux. Login-startup registration, firmware-verified simulator parity,
remaining upstream integrations and signed installers remain planned. The wiki's
concept pages describe the intended complete product; the getting-started page
records what is implemented now.

CI builds and tests Windows, Linux and macOS; CI publishes self-contained x64 and ARM64
preview archives for all three platforms. Wiki publishing uses the built-in Actions token. A weekly
upstream check opens or updates a review issue when the original repository
changes. See [automation setup](docs/wiki/Project-Setup.md).

Documentation checks:

```shell
python scripts/check_docs.py
python -m unittest discover -s scripts/tests -v
```

Contributions: [CONTRIBUTING.md](CONTRIBUTING.md). License: [MIT](LICENSE).

## Agent setup and background use

```shell
spn agents install codex --dry-run
spn agents install codex
spn agents install claude
spn agents install kiro
spn agents install copilot
spn agents install opencode
spn host start --phone default
spn host status
spn host stop
```

See [agent integrations](docs/wiki/Agent-Integrations.md) for provider capabilities,
configuration backups and trust requirements, and [host management](docs/wiki/Host-Management.md)
for logs and foreground use. Additional providers remain planned.

## Animation studio and scripting

```shell
spn animations preview cyan-roll --both
spn animations edit --file custom.LED --model dot
spn animations validate custom.LED --quiet
spn animations import personal --file custom.LED --model dot
spn animations apply personal --model dot --phone default --brightness 40
spn profiles set personal --state Working --pattern cyan-roll --brightness 40
spn host start --phone default --profile personal --model dot
spn about credits
spn about licenses --full
```

Run with no arguments in a terminal for arrow-key menus and guided setup. Review
shows the single-line command for copying into scripts. Redirected input/output,
`--no-interactive`, `--quiet` and `--json` never open menus. Errors use stderr and
nonzero exit codes. Preview is entirely Spectre.Console and supports pause,
frame stepping and restart; terminal colors/timing approximate the firmware.

See [animations](docs/wiki/Animations.md) and
[scripting and menus](docs/wiki/Scripting-and-Menus.md). `docs --offline` reads
bundled documentation; `about` provides manufacturer/upstream/project links and
licensed dependency credits. Browser opening requires `--open`.

## Verified updates

```shell
spn update check
spn update install --prerelease --dry-run
spn host stop
spn update install --prerelease
spn update status
```

The updater selects a published GitHub release for the current OS/architecture,
verifies SHA-256, stages the complete distribution and replaces it after the CLI
exits. A backup and startup probe support rollback. Use self-contained packages
with an installation manifest; older previews need one manual upgrade. Stop the
host first and confirm `installed` before restarting it. See
[updating and recovery](docs/wiki/Updating.md). Adding the release workflow does not
publish a release. A matching version tag or manual Prepare release run on `main`
builds and verifies six archives, then creates an unpublished release draft. Published
versions are refused; repeat runs reuse complete drafts or resume their original artifacts.
Publishing the reviewed draft is a separate explicit release action.

### Device storage and firmware

```text
spn storage status --json
spn storage off --device SPD-000006
spn firmware version --json
spn firmware upgrade --device E:\ --dry-run
spn firmware upgrade --device E:\
```

Firmware packages are verified against checksums and the device model/version.
Windows read-only Pro updates use `--read-only`; raw Dot USB control currently
supports Linux/macOS with system libusb. A safe Windows USB backend remains open. Storage on/off saves the preference; safely eject and
reconnect to apply it. See [device protocols](docs/wiki/Devices-and-Protocols.md)
for prerequisites, transfer semantics and hardware acceptance limits.

## .NET library

Use the `SidePulse.NET` NuGet package in .NET 10 applications to discover mounted
devices and send LED programs to USB devices or phones. The
[consumer sample](samples/SidePulse.Consumer/README.md) includes usage and a
local package test.

```sh
dotnet add package SidePulse.NET --version 0.1.0-preview.1
```

Published GitHub releases trigger the NuGet workflow for the same tagged source.
The library version advances separately from the CLI version. Releases that
reuse an existing library version leave that NuGet version in place.
