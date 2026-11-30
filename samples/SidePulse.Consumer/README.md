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

The **Publish NuGet preview** workflow uses NuGet Trusted Publishing
through GitHub OIDC. It tests the package before requesting a short-lived
publishing credential. The package version advances independently of the CLI.

1. In GitHub, configure the `nuget-preview` environment for deployments from
   `main` and tags matching `v*`. Add the environment variable `NUGET_USER` with the NuGet.org
   profile name that owns the publishing policy.
2. In NuGet.org, add a Trusted Publishing policy with GitHub owner
   `Anheledir`, repository `SidePulse.NET`, workflow file
   `nuget-preview.yml`, and environment `nuget-preview`. Scope it to
   `SidePulse.NET` and allow publishing new packages for the first upload,
   and new versions for subsequent uploads.
3. Publish the reviewed GitHub release. Its tag must point to a commit on
   `main` and match the CLI version in that commit. The workflow builds and
   tests the NuGet package from the tagged source. It skips an existing
   package version. To publish library changes, bump the library version
   and update the sample package reference before preparing the release.
4. For a standalone library preview, dispatch the same workflow on `main`
   with the exact prerelease version from the library project.

See the [NuGet Trusted Publishing guide](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing).
