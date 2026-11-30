using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using SidePulse.Core;
using Xunit;

namespace SidePulse.Tests;

public sealed class FirmwareTests
{
    private static byte[] Package(string product = "dot", bool corrupt = false, bool duplicate = false)
    {
        var files = new Dictionary<string, byte[]>
        {
            ["FIRMWARE.BIN"] = [1, 2, 3, 4],
            ["README.txt"] = Encoding.UTF8.GetBytes($"SidePulse {(product == "dot" ? "Dot" : "Pro")} firmware update - version 1.1.17\n"),
            ["RELEASE_NOTES.txt"] = "Test release\n"u8.ToArray()
        };
        files["SHA256SUMS.txt"] = Encoding.UTF8.GetBytes(string.Join('\n', files.Select(f => $"{Convert.ToHexString(SHA256.HashData(f.Value)).ToLowerInvariant()}  {f.Key}")));
        if (corrupt) files["FIRMWARE.BIN"][0] ^= 1;
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            foreach (var (name, bytes) in files) { using var entry = zip.CreateEntry(name).Open(); entry.Write(bytes); }
            if (duplicate) zip.CreateEntry("FIRMWARE.BIN");
        }
        return output.ToArray();
    }
    [Fact]
    public void OtaPackageChecksEveryFileAndModel()
    {
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, Firmware.ReadPackage(Package(), "sidepulse-dot-1.1.17-ota.zip").Payload);
        Assert.Throws<InvalidDataException>(() => Firmware.ReadPackage(Package(corrupt: true), "sidepulse-dot-1.1.17-ota.zip"));
        Assert.Throws<InvalidDataException>(() => Firmware.ReadPackage(Package(duplicate: true), "sidepulse-dot-1.1.17-ota.zip"));
        Assert.Throws<InvalidDataException>(() => Firmware.ReadPackage(Package(), "sidepulse-pro-1.1.17-ota.zip"));
        Assert.Throws<InvalidDataException>(() => Firmware.ReadPackage(Package(), "../sidepulse-dot-1.1.17-ota.zip"));
        Assert.Throws<InvalidDataException>(() => Firmware.ParseChecksums(Encoding.UTF8.GetBytes(new string('0', 64) + "  test\n" + new string('0', 64) + "  test")));
    }
    [Fact]
    public async Task TransferGuardsIdentityDowngradeAndDryRun()
    {
        var root = Path.Combine(Path.GetTempPath(), "SidePulse firmware ü " + Guid.NewGuid()); Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "STATUS.TXT"); File.WriteAllText(path, "app_version 1.1.16\nserial SPD-000123\n");
            var device = Firmware.ReadDevice(root);
            var package = Firmware.ReadPackage(Package(), "sidepulse-dot-1.1.17-ota.zip");
            Assert.Equal("verified", (await Firmware.Upgrade(device, package, true)).State);
            Assert.False(File.Exists(Path.Combine(root, "FIRMWARE.BIN")));
            await Assert.ThrowsAsync<InvalidDataException>(() => Firmware.Upgrade(device, package with { Product = "pro" }, false));
            await Assert.ThrowsAsync<InvalidDataException>(() => Firmware.Upgrade(device, package with { Version = "1.1.15" }, false));
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Firmware.Upgrade(device, package, false, token: cancellation.Token));
            }
            Assert.False(File.Exists(Path.Combine(root, "FIRMWARE.BIN")));
            File.WriteAllText(Path.Combine(root, "LEDS.LED"), "off");
            var transfer = Firmware.Upgrade(device, package, false);
            Assert.Throws<IOException>(() => DeviceTransport.Write(root, new LedProgram("off")));
            Assert.Equal("transferred-reconnect-to-confirm", (await transfer).State);
            DeviceTransport.Write(root, new LedProgram("off"));
            Assert.Equal(package.Payload, File.ReadAllBytes(Path.Combine(root, "FIRMWARE.BIN")));
            File.WriteAllText(path, "app_version 1.1.16\nserial SPD-999999\n");
            await Assert.ThrowsAsync<IOException>(() => Firmware.Upgrade(device, package, false));
        }
        finally { Directory.Delete(root, true); }
    }
    [Theory]
    [InlineData("v1.1", "1.1.0")]
    [InlineData("1.1.17", "1.1.17")]
    public void VersionNormalization(string text, string expected) => Assert.Equal(expected, Firmware.NormalizeVersion(text));
    [Theory]
    [InlineData("../1.1.17")]
    [InlineData("1.1.17-beta")]
    [InlineData("1.1.17\n")]
    public void InvalidVersionIsRejected(string text) => Assert.Throws<ArgumentException>(() => Firmware.NormalizeVersion(text));
    [Fact]
    public async Task StorageSaveIsAcknowledgedAndNeverReplaysAnUncertainOut()
    {
        var ready = new StorageStatus(false, true, "READY"); var writes = 0; var reads = 0;
        var result = await UsbStorage.Save(() => ++reads == 1 ? ready : new(true, true, "READY"), value => { Assert.True(value); writes++; }, true);
        Assert.True(result.Saved); Assert.Equal(1, writes);
        writes = 0;
        await Assert.ThrowsAsync<IOException>(() => UsbStorage.Save(() => ready, _ => { writes++; throw new IOException("lost acknowledgement"); }, true));
        Assert.Equal(1, writes);
        await Assert.ThrowsAsync<IOException>(() => UsbStorage.Save(() => ready with { State = "BUSY" }, _ => writes++, true));
        Assert.Equal(1, writes);
    }
    [Fact]
    public void StorageStatusRejectsOldOrMalformedFirmware()
    {
        Assert.Equal(new StorageStatus(true, false, "READY"), UsbStorage.Decode([83, 80, 83, 49, 1, 0, 0, 0]));
        Assert.Throws<InvalidDataException>(() => UsbStorage.Decode([83, 80, 83, 49, 2, 0, 0, 0]));
        Assert.Throws<InvalidDataException>(() => UsbStorage.Decode([83, 80, 83, 49, 1, 0, 0, 1]));
        Assert.Throws<InvalidDataException>(() => UsbStorage.Decode(new byte[7]));
    }
    [Fact]
    public void Read2MeFramingMatchesPublicWireFormat()
    {
        Assert.Equal((ushort)0x29b1, Read2Me.Crc("123456789"u8));
        var symbols = Read2Me.Frame(0x12345678, 3, 0, [1, 2, 3]);
        Assert.Equal(new[] { 16, 16, 1, 2, 3, 4 }, symbols[..6]);
        Assert.Equal(new[] { 17, 17, 4, 3, 2, 1 }, symbols[^6..]);
        var bytes = symbols[6..^6].Chunk(2).Select(p => (byte)(p[0] * 16 + p[1])).ToArray();
        Assert.Equal("01123456780C4649524D574152452E42494E00000003000000000003010203", Convert.ToHexString(bytes[..^2]));
        Assert.Equal(Read2Me.Crc(bytes.AsSpan(0, bytes.Length - 2)), System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(bytes.Length - 2)));
        Assert.Throws<ArgumentException>(() => Read2Me.Frame(0, 1, 0, [1]));
        Assert.Throws<InvalidDataException>(() => Read2Me.Decode(new byte[512]));
    }
    [Fact]
    public async Task Read2MeCacheProbePreventsAnyFirmwareFrames()
    {
        var data = new byte[64]; "READ2ME1"u8.CopyTo(data); data[8] = 1;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(40), 1024);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(62), Read2Me.Crc(data.AsSpan(0, 62)));
        var sector = new byte[512]; "<!--READ2ME1:"u8.CopyTo(sector.AsSpan(256)); Encoding.ASCII.GetBytes(Convert.ToHexString(data).ToLowerInvariant()).CopyTo(sector, 269); "-->\n"u8.CopyTo(sector.AsSpan(397));
        var reads = new List<int>();
        await Assert.ThrowsAsync<IOException>(() => Read2Me.Upload(symbol => { reads.Add(symbol); return sector; }, [1, 2, 3]));
        Assert.Equal(new[] { 18, 16, 16, 1, 2, 3, 4, 16, 18 }, reads);
    }
    [Theory]
    [InlineData("--dryrun")]
    [InlineData("--dry-run=false")]
    [InlineData("--file")]
    [InlineData("--device=")]
    public void MaintenanceTyposFailBeforeHardwareAccess(string option)
    {
        Assert.Throws<ArgumentException>(() => SidePulse.Cli.MaintenanceArguments.Validate(["firmware", "upgrade", option]));
    }
    [Fact]
    public void MaintenanceArgumentsAcceptExplicitPathsAndRejectDuplicates()
    {
        SidePulse.Cli.MaintenanceArguments.Validate(["firmware", "upgrade", "--device", "C:\\SidePulse ü", "--file=sidepulse-dot-1.1.17-ota.zip", "--dry-run", "--json"]);
        Assert.Throws<ArgumentException>(() => SidePulse.Cli.MaintenanceArguments.Validate(["storage", "off", "--device=a", "--device=b"]));
    }
    [Fact]
    public async Task Read2MeValidatesCompleteFirmwareAcknowledgement()
    {
        var symbols = new List<int>(); var statusReads = 0;
        byte[] Read(int symbol)
        {
            if (symbol != 18) { symbols.Add(symbol); return new byte[512]; }
            var data = new byte[64]; "READ2ME1"u8.CopyTo(data); data[8] = 1;
            void U(int offset, uint value) => System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
            U(40, 1024);
            if (++statusReads > 1) { U(32, 7); U(50, 1); }
            if (statusReads > 2)
            {
                var packet = symbols.Skip(7 + 6).Take(66).Chunk(2).Select(p => (byte)((p[0] << 4) | p[1])).ToArray();
                data[9] = 3; data[11] = 2;
                packet.AsSpan(1, 4).CopyTo(data.AsSpan(12)); U(16, 3); U(20, 3);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(44), 0xadad);
            }
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(62), Read2Me.Crc(data.AsSpan(0, 62)));
            var sector = new byte[512]; "<!--READ2ME1:"u8.CopyTo(sector.AsSpan(256));
            Encoding.ASCII.GetBytes(Convert.ToHexString(data).ToLowerInvariant()).CopyTo(sector, 269); "-->\n"u8.CopyTo(sector.AsSpan(397));
            return sector;
        }
        await Read2Me.Upload(Read, [1, 2, 3]);
        Assert.Equal(3, statusReads);
        Assert.Equal(7 + 6 + 66 + 6, symbols.Count);
    }
    [Fact]
    public async Task WindowsStorageStatusCannotInitializeACapturingBackend()
    {
        if (!OperatingSystem.IsWindows()) return;
        var error = await Assert.ThrowsAsync<PlatformNotSupportedException>(() => UsbStorage.Execute("status", null, false));
        Assert.Contains("safe Windows control backend", error.Message);
    }
}
