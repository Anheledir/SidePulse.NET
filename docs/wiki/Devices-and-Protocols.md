> Implementation update: QR/SSE pairing for the default iPhone bridge and encrypted
> native link storage are implemented on Windows, macOS and Linux. Android and custom bridge origins remain planned.
> Hardware and TestFlight app verification are still pending. See [[Getting-Started]].

# Devices and protocols

## Local hardware

SidePulse devices accept a plain-text LED program through `LEDS.LED` on compatible
mounted volumes. Preserve upstream syntax, validation and byte limits before
writing. Use explicit destination selection when discovery is ambiguous.

Windows discovery should identify volumes without recursively scanning disks.
Handle removal, read-only media, interrupted writes and concurrent access. Raw USB
and read-only transports are separate work and must not be implied by file-write support.

## Phones

Reuse the original pairing and bridge protocol instead of inventing a new one.
Document the selected bridge origin and target identity. Store credentials using
current-user protection where feasible, with an explicit secure migration path.

Silent LED updates and visible notifications are separate intents. Check the actual
upstream implementation: do not assume command names alone define notification
behavior. Preserve production/development and Android token distinctions.

## Delivery evidence

| Evidence | Meaning |
|---|---|
| Queued locally | Host accepted the output request |
| Written and flushed to volume | OS accepted the file write; firmware acknowledgement may be unavailable |
| Bridge accepted | Bridge accepted the phone request |
| Phone/device acknowledgement | Only show this when the protocol provides real confirmation |

Retry bounded transient failures with deduplication and cancellation. Never endlessly
replay an outdated working state after a newer waiting/completed state was observed.
A later migration or relay feature must preserve source machine identity.

Protocol fixtures should be derived from the pinned upstream source revision and
redacted captures, with attribution recorded alongside them.

## Firmware updates

```text
spn firmware version --json
spn firmware upgrade --device E:\ --dry-run
spn firmware upgrade --device E:\
spn firmware upgrade --device E:\ --release-version 1.1.17
spn firmware upgrade --device E:\ --file sidepulse-dot-1.1.17-ota.zip
spn firmware upgrade --device E:\ --read-only
spn firmware upgrade --all --dry-run
```

`--release-version` selects firmware; SPN reserves `--version` for its own version.
The default source is the official `inteliwear/sidepulse` firmware directory.
Downloads and expanded packages are limited to 4 MiB. SPN checks the published
ZIP SHA-256, every embedded file checksum, archive layout, package/model/version,
connected device identity and downgrade protection before writing. SHA-256 detects
corruption; these packages do not provide an independent publisher signature.
Local ZIPs are checked against their internal checksums and model/version header.

Dry-run validates without creating device files or changing storage preferences.
Unknown or repeated maintenance options fail before hardware access. Multiple
devices require explicit selection or `--all`; all packages are verified first.
Stop the SPN host and other LED writers before upgrading. SPN serializes its own
file writes and holds the device lock for ten seconds after sending firmware.
A transferred image is **not** confirmed installation: keep connected, then
reconnect and run `firmware version` to verify the installed version. Failed or
ambiguous transfers are never automatically replayed.

Writable mounted Dot and Pro updates use a flushed `FIRMWARE.BIN` file on all
platforms, including Windows. A read-only **Pro** can use `--read-only` on Windows:
SPN reads aligned 512-byte sectors of `setup.html` with `FILE_FLAG_NO_BUFFERING`,
probes exact symbol delivery, and validates chunk/completion acknowledgements and
CRC. It refuses other sector sizes and cached/aggregated reads before uploading.
This Windows hardware path still needs physical-device acceptance; unit and CI
checks do not prove that a particular Windows storage stack supports it. The
read-only channel is currently Windows-only. Dot firmware requires writable storage.

## Dot USB storage

```text
spn storage status --json
spn storage off --device SPD-000006
spn storage on --device SPD-000006
spn storage on --device SPD-000006 --reconnect
```

Requires Dot firmware supporting SPI1/SPS1. Select by production serial or
`usb:BUS:ADDRESS`. Pro does not support this setting. `Saved` is the persisted
preference; `Active` is the current USB configuration. `on/off` saves the setting
and verifies acknowledgement. Safely eject any mounted Dot drive, then unplug and
reconnect to apply it. `--reconnect` can enable storage when it is already inactive;
it refuses to detach active storage. Unlike upstream macOS/Linux, SPN does not yet
automatically eject a mounted drive. No filesystem is forcibly unmounted.

USB control currently supports Linux/macOS with externally installed libusb 1.0.
Linux needs permission for VID `1a86`, PID `fe10`; macOS can use Homebrew libusb.
Windows Dot storage control is rejected **before** loading a native backend:
libusb's UsbDk backend captures the entire device on open and detaches it from
Windows PnP/storage drivers, even for a status query. SPN must not do that to a
mounted drive. Keep the normal mass-storage driver; do not replace it with
WinUSB/Zadig. A safe Windows control backend remains open in #82. Mounted Windows firmware
updates and the Windows read-only Pro channel do not require libusb/UsbDk.
SPN never installs drivers, claims interfaces, detaches kernel drivers, or resets
arbitrary USB devices.

`firmware version` also discovers storage-disabled Dots when USB access is available.
A USB-selected Dot upgrade requires a unique production serial. SPN temporarily
enables storage, verifies the reconnected serial/version, restores the saved
storage-off preference **before** sending image bytes, and matches the mounted drive.
If storage preparation fails, no firmware bytes are sent. Read the error and check
`storage status` before retrying. Hardware acceptance for these paths remains open.

## Device aliases and target inspection

```sh
spn target bind desk /path/to/sidepulse
spn target list --json
spn target inspect --device @desk --json
spn settings set --device @desk
spn target inspect
spn target remove desk
```

Aliases use the model and assigned serial from the mounted device's
`STATUS.TXT`. They follow a device across mount changes. Missing serials,
missing devices, and duplicate matches require an explicit path.

Listing reports `connected`, `disconnected` or `ambiguous` for every saved alias.
Only connected aliases report an unambiguous `LEDS.LED` path.

Inspection reports the effective target and whether it came from command
arguments, preferences, or automatic discovery. Explicit options override
preferences. Automatic selection chooses one mounted device, then a saved
phone if there are no mounted devices. An unavailable explicit or preferred
target reports an error. Inspection sends no output, changes no preferences
or vault data, and prints only the environment variable name for token targets.
