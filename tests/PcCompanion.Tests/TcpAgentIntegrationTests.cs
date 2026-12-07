using PcCompanion.Core.Agents;
using PcCompanion.Core.Protocol;

namespace PcCompanion.Tests;

public sealed class TcpAgentIntegrationTests
{
    [Fact]
    public async Task Welcome_AdvertisesAgentCapability_AndAgentChangeDeliversSnapshotAndEvent()
    {
        await using var harness = await TestServerHarness.StartAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var client = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);

        var welcome = await client.HandshakeAsync(timeout.Token);
        Assert.Contains("agent.v1", welcome.Capabilities);

        var task = new AgentTaskSnapshot(
            "trae:10:100:1",
            string.Empty,
            "running",
            "trae",
            "Trae",
            "dedicated",
            DateTime.UtcNow,
            DateTime.UtcNow);
        var snapshot = harness.Snapshots.UpdateAgentTasks(new[] { task });
        await harness.Server.BroadcastAgentChangedAsync(snapshot, new AgentTaskChange(task, "started"));

        var snapshotMessage = await client.ReadAsync<SnapshotMessage>(timeout.Token);
        var eventMessage = await client.ReadAsync<EventMessage>(timeout.Token);

        var delivered = Assert.Single(snapshotMessage.Snapshot.AgentTasks);
        Assert.Equal("trae", delivered.AppId);
        Assert.Equal("dedicated", delivered.Confidence);
        Assert.Equal("agent.task.changed", eventMessage.EventType);
        Assert.Equal("started", eventMessage.Payload.GetProperty("change").GetString());
        Assert.Equal("trae", eventMessage.Payload.GetProperty("task").GetProperty("appId").GetString());
    }
}
