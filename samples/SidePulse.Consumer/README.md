# SidePulse.NET for .NET applications

This .NET 10 preview package supports mounted SidePulse drives and SidePulse
phones through the official bridge. The CLI uses the same delivery client.

```csharp
using SidePulse.Core;

using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
var client = new SidePulseClient(http, deviceLockDirectory);
var program = LedProgram.ForState(AgentState.Working);
var result = await client.SendToDeviceAsync(selectedDevicePath, program, cancellationToken);
```

Pass a mount directory or an existing `LEDS.LED` path. Use
`DiscoverDevices()` to list mounted devices before selecting one.
Use `SendToPhoneAsync` with a caller-supplied phone token. Keep tokens out of
logs and source control. Neither sending method reads saved CLI credentials.
Your application owns the HTTP client, credential storage and lock directory.
Use a shared lock directory for cooperating processes. SPN uses the
`device-locks` subdirectory of its configuration directory.

`DeviceWritten` means the file write and flush completed. `BridgeAccepted` means
the bridge returned success. Physical display is outside these acknowledgements.
Cancellation is honored before writing and during HTTP requests. A started device
write finishes without cancellation, and OS I/O timeouts apply to an unresponsive
mount. Device discovery uses the operating system's mounted volumes. Phone
requests use the timeout configured on your HTTP client.

Use an explicitly constructed `AnimationLibrary` for named animations and profiles
in an application-owned directory. The package starts with a preview API, and
its public API may change before 1.0. Host management, CLI setup and firmware
management are outside the supported preview client contract.

## Run the sample from a checkout

```sh
python scripts/nuget_smoke.py
```

The script builds a local package and runs the sample against that package.
The default mode uses a simulated LED file and HTTP bridge. With the sample
restored, pass `discover`, `usb PATH`, or `phone` after `--` to use a real target.
For `phone`, supply your token through `SIDEPULSE_SAMPLE_PHONE_TOKEN`.

## Publishing a preview

Configure the repository environment `nuget-preview` with required reviewers,
a deployment restriction to `main`, and a package-scoped `NUGET_API_KEY`.
Check package ID ownership in the publishing account before the first upload.
The manually dispatched **Publish NuGet preview** workflow accepts the exact
preview version from the project, tests the built package, then uploads the
package and its symbols. The package version advances independently of the CLI.
