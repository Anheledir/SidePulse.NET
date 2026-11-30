namespace SidePulse.Core;

/// <summary>The transport operation accepted by the host or bridge.</summary>
public enum DeliveryOutcome
{
    /// <summary>The mounted LED file was written and flushed.</summary>
    DeviceWritten,
    /// <summary>The phone bridge returned a successful HTTP response.</summary>
    BridgeAccepted
}

/// <summary>Sends LED programs to explicitly selected SidePulse devices and phones.</summary>
public sealed class SidePulseClient
{
    private readonly PhoneBridge bridge;
    private readonly string deviceLockDirectory;

    /// <summary>Creates a client using a caller-owned HTTP client and device lock directory.</summary>
    /// <remarks>Use the same lock directory in cooperating processes. The HTTP client is never disposed by this class.</remarks>
    public SidePulseClient(HttpClient httpClient, string deviceLockDirectory)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceLockDirectory);
        this.deviceLockDirectory = Path.GetFullPath(deviceLockDirectory);
        bridge = new PhoneBridge(httpClient);
    }

    /// <summary>Lists mounted devices with an existing LEDS.LED file.</summary>
    public IReadOnlyList<Device> DiscoverDevices() => DeviceTransport.Discover();

    /// <summary>Writes to the specified mounted directory or LEDS.LED file.</summary>
    /// <remarks>Cancellation is checked before writing. Once writing starts, the operation finishes the write and flush.</remarks>
    public Task<DeliveryOutcome> SendToDeviceAsync(string path, LedProgram program, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(program);
        // Capture relative paths before queuing work so a later working-directory change cannot redirect the write.
        var fullPath = Path.GetFullPath(path);
        return Task.Run(() =>
        {
            DeviceTransport.Write(fullPath, program, deviceLockDirectory, cancellationToken);
            return DeliveryOutcome.DeviceWritten;
        }, cancellationToken);
    }

    /// <summary>Requests delivery through the phone bridge using a caller-supplied phone token.</summary>
    /// <remarks>Bridge acceptance does not confirm physical display. The HTTP client's timeout applies.</remarks>
    public async Task<DeliveryOutcome> SendToPhoneAsync(string token, LedProgram program, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        ArgumentNullException.ThrowIfNull(program);
        cancellationToken.ThrowIfCancellationRequested();
        await bridge.SendAsync(token, program, cancellationToken).ConfigureAwait(false);
        return DeliveryOutcome.BridgeAccepted;
    }
}
