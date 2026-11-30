using System.Net;
using SidePulse.Core;

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
var root = Path.Combine(Path.GetTempPath(), "SidePulse sample " + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    using var http = args is ["phone"] ? new HttpClient() : new HttpClient(new SimulatedBridge());
    var client = new SidePulseClient(http, Path.Combine(root, "locks"));
    switch (args)
    {
        case ["discover"]:
            foreach (var device in client.DiscoverDevices()) Console.WriteLine(device.Path);
            break;
        case ["usb", var path]:
            Console.WriteLine(await client.SendToDeviceAsync(path, LedProgram.ForState(AgentState.Working), timeout.Token));
            break;
        case ["phone"]:
            var token = Environment.GetEnvironmentVariable("SIDEPULSE_SAMPLE_PHONE_TOKEN")
                ?? throw new InvalidOperationException("Set SIDEPULSE_SAMPLE_PHONE_TOKEN before sending.");
            Console.WriteLine(await client.SendToPhoneAsync(token, LedProgram.ForState(AgentState.Working), timeout.Token));
            break;
        case []:
            var deviceFile = Path.Combine(root, "LEDS.LED");
            File.WriteAllText(deviceFile, "off");
            var library = new AnimationLibrary(Path.Combine(root, "animations"));
            var program = library.Get("solid-green", DeviceModel.Dot);
            library.SaveProfile("sample", new(new() { [AgentState.Working] = "solid-green" }, 40));
            var profile = library.LoadProfile("sample");
            program = AnimationLibrary.WithBrightness(program, profile.Brightness);
            if (await client.SendToDeviceAsync(deviceFile, program, timeout.Token) != DeliveryOutcome.DeviceWritten
                || File.ReadAllText(deviceFile) != program.Text)
                throw new InvalidOperationException("Mounted device simulation failed.");
            var fixtureToken = new string('a', 64);
            if (await client.SendToPhoneAsync(fixtureToken, program, timeout.Token) != DeliveryOutcome.BridgeAccepted)
                throw new InvalidOperationException("Bridge simulation failed.");
            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel();
                try
                {
                    await client.SendToDeviceAsync(deviceFile, new LedProgram("off"), cancelled.Token);
                    throw new InvalidOperationException("Cancelled send completed.");
                }
                catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
                if (File.ReadAllText(deviceFile) != program.Text) throw new InvalidOperationException("Cancelled send changed the device.");
            }
            Console.WriteLine("USB, phone bridge and cancellation simulations passed.");
            break;
        default:
            throw new ArgumentException("Use discover, usb PATH, phone, or no arguments for the simulation.");
    }
}
finally
{
    Directory.Delete(root, recursive: true);
}

sealed class SimulatedBridge : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Post || request.RequestUri?.Host != "bridge.sidepulse.io"
            || !(await request.Content!.ReadAsStringAsync(cancellationToken)).Contains("\"leds\"", StringComparison.Ordinal))
            throw new InvalidOperationException("Unexpected bridge request.");
        return new(HttpStatusCode.OK);
    }
}
