using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text.Json.Nodes;
using AnyHub.Models;
using AnyHub.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: DoNotParallelize]

namespace AnyHub.Tests;

[TestClass]
public sealed class StabilityTests
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "AnyHub.Tests-" + Guid.NewGuid().ToString("N"));

    [TestInitialize]
    public void SetUp() => Directory.CreateDirectory(_dir);

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_dir, true);

    private DriverEngine Open() => new(_dir, false);

    private void Write(string file, string json) => File.WriteAllText(Path.Combine(_dir, file), json);

    private static List<ManagedDeviceState> Poll(DriverEngine engine) =>
        engine.PollAllDevices([], new(), new(), new(), 0, true, false, false, false, 0);

    [TestMethod]
    public async Task WatcherSeesFinalAtomicReplacement()
    {
        using var engine = new DriverEngine(_dir, true);
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.DriversChanged += () =>
        {
            if (engine.GetProfileById("device")?.Name == "Final") changed.TrySetResult();
        };
        var path = Path.Combine(_dir, "device.json");
        AtomicFile.Write(path, """{"id":"device","name":"Original"}""");
        AtomicFile.Write(path, """{"id":"device","name":"Final"}""");
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual("Final", engine.GetProfiles().Single().Name);
    }

    [TestMethod]
    public void FailedReplacementPreservesPreviousState()
    {
        string path = Path.Combine(_dir, "state.json");
        AtomicFile.Write(path, "old");
        using (var reader = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try
            {
                AtomicFile.Write(path, "new");
                Assert.Fail("Replacing a file without delete sharing should fail.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Assert.AreEqual("old", File.ReadAllText(path));
        Assert.IsEmpty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [TestMethod]
    public void ExampleProfilesStillLoad()
    {
        var examples = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "examples"), "*.json");
        Assert.IsNotEmpty(examples);
        foreach (string file in examples) File.Copy(file, Path.Combine(_dir, Path.GetFileName(file)));
        using var engine = Open();
        Assert.HasCount(examples.Length, engine.GetProfiles());
    }

    [TestMethod]
    public void InvalidFilesCannotInterruptHealthyProfiles()
    {
        Write("a.json", """{"id":"broken","name":"Broken","wiredPids":null}""");
        Write("b.json", "{");
        Write("c.json", """{"id":"ok","name":"OK","protocol":"presence-only"}""");
        using var engine = Open();
        Assert.AreEqual("ok", Poll(engine).Single().Id);
        Assert.IsFalse(engine.InstallProfile(new() { Id = "ok", Name = "Bad", VerifyOffset = -1 }).ok);
        Assert.AreEqual("OK", engine.GetProfileById("ok")!.Name);
    }

    [TestMethod]
    public void RuntimeFailureDoesNotSuppressNextDevice()
    {
        Write("a.json", """{"id":"broken","name":"Broken"}""");
        Write("b.json", """{"id":"ok","name":"OK"}""");
        using var engine = Open();
        engine.GetProfileById("broken")!.WiredPids = null!;
        var devices = Poll(engine);
        Assert.HasCount(2, devices);
        StringAssert.StartsWith(devices[0].PollStatus, "轮询失败");
        Assert.AreEqual("ok", devices[1].Id);
    }

    [TestMethod]
    public void UpdateAndRemoveUseActualFilename()
    {
        Write("custom.json", """{"id":"mouse","name":"Old"}""");
        Write("mouse.json", """{"id":"other","name":"Other"}""");
        using var engine = Open();
        Assert.IsTrue(engine.InstallProfile(new() { Id = "mouse", Name = "New" }).ok);
        Assert.AreEqual("New", engine.GetProfileById("mouse")!.Name);
        Assert.IsTrue(engine.RemoveProfile("MOUSE"));
        Assert.IsFalse(File.Exists(Path.Combine(_dir, "custom.json")));
        Assert.AreEqual("other", engine.GetProfiles().Single().Id);
    }

    [TestMethod]
    public void McpListSeesExternalInstallAndRemoval()
    {
        using var reader = Open();
        using var writer = Open();
        string List() => McpServer.HandleToolCall(1, new JsonObject { ["name"] = "anyhub_list_drivers" },
            new(), reader, new(), new())["result"]!["content"]![0]!["text"]!.GetValue<string>();
        Assert.IsTrue(writer.InstallProfile(new() { Id = "mouse", Name = "Demo" }).ok);
        StringAssert.Contains(List(), "Demo");
        Assert.IsTrue(writer.RemoveProfile("mouse"));
        Assert.IsEmpty(JsonNode.Parse(List())!["drivers"]!.AsArray());
    }

    [TestMethod]
    public void MissingChargeByteAllowsWirelessLowBatteryAlert()
    {
        var state = new ManagedDeviceState { BatteryPercent = 5, BatterySource = "hid-hardware", Connected = true };
        DriverEngine.ApplyChargingFallback(state, new(), new());
        Assert.AreEqual("discharging", state.ChargingState);
        state.ChargingState = "full";
        DriverEngine.ApplyChargingFallback(state, new(), new());
        Assert.AreEqual("full", state.ChargingState);
    }

    [TestMethod]
    public void UnmatchedHeadsetDoesNotBindDefaultSpeakers()
    {
        Write("audio.json", """{"id":"h","name":"H","category":"headset"}""");
        using var engine = Open();
        Assert.IsFalse(Poll(engine).Single().Connected);
        Assert.IsFalse(new AudioService().GetAudioInfo([]).Found);
    }

    [TestMethod]
    public async Task RefreshBurstCoalescesAndPreservesFullScan()
    {
        var signal = new PollSignal();
        Parallel.For(0, 1000, i => signal.Request(i == 50));
        Assert.IsTrue(await signal.WaitAsync(0, default));
        using var cancel = new CancellationTokenSource();
        var next = signal.WaitAsync(5000, cancel.Token);
        Assert.IsFalse(next.IsCompleted);
        cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => next);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint mode, uint flags, IntPtr template);

    [TestMethod]
    public async Task CancelledNativeReadsDoNotConsumeNextResponse()
    {
        string name = Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096);
        var connected = server.WaitForConnectionAsync();
        // Match the HID handle: overlapped I/O without a managed completion port.
        using var client = CreateFile(@"\\.\pipe\" + name, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
        Assert.IsFalse(client.IsInvalid);
        await connected.WaitAsync(TimeSpan.FromSeconds(3));
        var handle = client.DangerousGetHandle();
        var buffer = new byte[4];
        for (int i = 0; i < 10; i++)
            Assert.IsFalse(DriverEngine.Transfer(handle, buffer, false, 5, out _));
        await server.WriteAsync(new byte[] { 42 }).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.IsTrue(DriverEngine.Transfer(handle, buffer, false, 1000, out uint count));
        Assert.AreEqual(1u, count);
        Assert.AreEqual((byte)42, buffer[0]);
        Assert.IsTrue(DriverEngine.Transfer(handle, buffer, true, 1000, out count));
        Assert.AreEqual(4u, count);
        using var timeout = new CancellationTokenSource(3000);
        await server.ReadExactlyAsync(buffer, timeout.Token);
        Assert.AreEqual((byte)42, buffer[0]);
    }
}
