using System.ComponentModel;
using PcCompanion.Core.Adb;
using PcCompanion.Core.Diagnostics;

namespace PcCompanion.Tests;

public sealed class AdbDeviceMonitorTests
{
    [Fact]
    public async Task Poll_CreatesReverseOncePerSerial_AndUsesExactArguments()
    {
        var runner = new FakeAdbRunner();
        runner.EnqueueDevices("SERIAL-1\tdevice\n");
        runner.EnqueueSuccess();
        runner.EnqueueDevices("SERIAL-1\tdevice\n");
        var diagnostics = new DiagnosticsStore();
        var monitor = new AdbDeviceMonitor(runner, diagnostics, null, null, 17860);

        var first = await monitor.PollOnceAsync();
        var second = await monitor.PollOnceAsync();

        Assert.Equal(AdbMonitorState.Ready, first.State);
        Assert.Equal(AdbMonitorState.Ready, second.State);
        Assert.Equal(3, runner.Commands.Count);
        Assert.Equal(new[] { "devices" }, runner.Commands[0].Arguments);
        Assert.Equal(new[] { "-s", "SERIAL-1", "reverse", "tcp:17860", "tcp:17860" }, runner.Commands[1].Arguments);
        Assert.Equal(new[] { "devices" }, runner.Commands[2].Arguments);
        Assert.DoesNotContain(diagnostics.Entries, entry => entry.Category == "ADB");
    }

    [Fact]
    public async Task Poll_UsesConfiguredSerial_WhenMultipleDevicesAreAuthorized()
    {
        var runner = new FakeAdbRunner();
        runner.EnqueueDevices("SERIAL-A\tdevice\nSERIAL-B\tdevice\n");
        runner.EnqueueSuccess();
        var monitor = new AdbDeviceMonitor(runner, new DiagnosticsStore(), "custom-adb.exe", "SERIAL-B", 17860);

        var status = await monitor.PollOnceAsync();

        Assert.Equal(AdbMonitorState.Ready, status.State);
        Assert.Equal("SERIAL-B", status.Serial);
        Assert.Equal("custom-adb.exe", runner.Commands[0].Executable);
        Assert.Equal(new[] { "-s", "SERIAL-B", "reverse", "tcp:17860", "tcp:17860" }, runner.Commands[1].Arguments);
    }

    [Fact]
    public async Task Poll_ReportsUnauthorizedDevice_AndDoesNotReverse()
    {
        var runner = new FakeAdbRunner();
        runner.EnqueueDevices("SERIAL-1\tunauthorized\n");
        var diagnostics = new DiagnosticsStore();
        var monitor = new AdbDeviceMonitor(runner, diagnostics, null, null, 17860);

        var status = await monitor.PollOnceAsync();

        Assert.Equal(AdbMonitorState.Unauthorized, status.State);
        Assert.Single(runner.Commands);
        Assert.Contains(diagnostics.Entries, entry => entry.Category == "ADB" && entry.Code == "Unauthorized");
    }

    [Fact]
    public async Task Poll_ReportsMissingAdb_WithActionableDiagnostic()
    {
        var runner = new FakeAdbRunner
        {
            Handler = (_, _, _) => throw new Win32Exception(2, "The system cannot find the file specified.")
        };
        var diagnostics = new DiagnosticsStore();
        var monitor = new AdbDeviceMonitor(runner, diagnostics, "missing-adb.exe", null, 17860);

        var status = await monitor.PollOnceAsync();

        Assert.Equal(AdbMonitorState.AdbNotFound, status.State);
        Assert.Contains("missing-adb.exe", status.Message);
        Assert.Contains(diagnostics.Entries, entry => entry.Code == "AdbNotFound");
    }

    [Fact]
    public async Task Poll_RetriesFailedReverse_AndClearsDiagnosticAfterRecovery()
    {
        var runner = new FakeAdbRunner();
        runner.EnqueueDevices("SERIAL-1\tdevice\n");
        runner.Enqueue(new AdbCommandResult(1, string.Empty, "cannot bind"));
        runner.EnqueueDevices("SERIAL-1\tdevice\n");
        runner.EnqueueSuccess();
        var diagnostics = new DiagnosticsStore();
        var monitor = new AdbDeviceMonitor(runner, diagnostics, null, null, 17860);

        var failed = await monitor.PollOnceAsync();
        Assert.Equal(AdbMonitorState.ReverseFailed, failed.State);
        Assert.Contains(diagnostics.Entries, entry => entry.Code == "ReverseFailed");

        var recovered = await monitor.PollOnceAsync();
        Assert.Equal(AdbMonitorState.Ready, recovered.State);
        Assert.DoesNotContain(diagnostics.Entries, entry => entry.Category == "ADB");
        Assert.Equal(4, runner.Commands.Count);
    }

    [Fact]
    public void ParseDevices_FiltersHeadersAndPreservesNonAuthorizedStates()
    {
        var output = "List of devices attached\r\nA\tdevice\r\nB\tunauthorized\r\nC\toffline\r\n\r\n";

        var devices = AdbDeviceMonitor.ParseDevices(output);

        Assert.Collection(
            devices,
            device => Assert.Equal(new AdbDevice("A", "device"), device),
            device => Assert.Equal(new AdbDevice("B", "unauthorized"), device),
            device => Assert.Equal(new AdbDevice("C", "offline"), device));
    }

    private sealed class FakeAdbRunner : IAdbCommandRunner
    {
        private readonly Queue<AdbCommandResult> _results = new();
        public List<RecordedCommand> Commands { get; } = new();
        public Func<string, IReadOnlyList<string>, CancellationToken, Task<AdbCommandResult>>? Handler { get; init; }

        public void EnqueueDevices(string output) => Enqueue(new AdbCommandResult(0, output, string.Empty));

        public void EnqueueSuccess() => Enqueue(new AdbCommandResult(0, string.Empty, string.Empty));

        public void Enqueue(AdbCommandResult result) => _results.Enqueue(result);

        public Task<AdbCommandResult> RunAsync(
            string executable,
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken)
        {
            Commands.Add(new RecordedCommand(executable, arguments.ToArray()));
            if (Handler is not null)
            {
                return Handler(executable, arguments, cancellationToken);
            }

            return Task.FromResult(_results.Count > 0 ? _results.Dequeue() : new AdbCommandResult(0, string.Empty, string.Empty));
        }
    }

    private sealed record RecordedCommand(string Executable, IReadOnlyList<string> Arguments);
}
