using OpenCim.Secs.Contracts;
using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;

namespace OpenCim.Secs.Connector.Tests;

/// <summary>
/// t5 findings F2/F5：T7 与 Linktest 空闲到期抖动（CON-5），以及启动期线程池最小线程（D4）。
/// </summary>
public sealed class JitterAndThreadPoolTests
{
    [Fact]
    public async Task T7_IsJitteredWithinFivePercentBounds()
    {
        var clock = new ManualTimeProvider();
        // 抖动放大到 20%，便于用虚拟时钟观察边界；T7=10s → 实际到期落在 [8s, 12s]。
        await using var context = new ConnectorTestContext(
            clock: clock,
            t7: TimeSpan.FromSeconds(10),
            timerJitterFraction: 0.2);
        await context.StartPassiveAsync();
        var (peer, passiveId) = await context.ConnectRawAsync();
        await using (peer)
        {
            await context.WaitForTimeoutArmedAsync(passiveId, ConnectorTimeoutKind.NotSelected);

            // 下界之前不得到期（抖动允许缩短到 8s，但不会更早）。
            clock.AdvanceSeconds(7.9);
            Assert.True(context.Engine.TryGetConnectionSnapshot(passiveId, out _), "T7 不应在抖动下界之前触发。");
            Assert.DoesNotContain(
                context.Events.Events,
                e => e.ConnId == passiveId && e.EventType == ConnectorEventType.TcpDisconnected);

            // 超过上界必然到期。
            clock.AdvanceSeconds(5);
            var disconnected = await context.WaitForDisconnectAsync(passiveId);
            Assert.Equal(DisconnectReason.Timeout, disconnected.Reason);
        }
    }

    [Fact]
    public async Task LinktestIdle_IsJitteredWithinFivePercentBounds()
    {
        var clock = new ManualTimeProvider();
        // LinktestIdle=15s，20% 抖动 → 实际到期落在 [12s, 18s]。
        await using var context = new ConnectorTestContext(
            clock: clock,
            t6: TimeSpan.FromSeconds(5),
            linktestIdle: TimeSpan.FromSeconds(15),
            timerJitterFraction: 0.2);
        await context.StartPassiveAsync();
        context.Resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = context.DeviceId;
        var (peer, passiveId) = await context.ConnectRawAsync();
        await using (peer)
        {
            await peer.SelectAsync();
            await context.WaitForStateAsync(passiveId, HsmsState.Selected);

            clock.AdvanceSeconds(11.9);
            Assert.Equal(0, context.Engine.Metrics.LinktestsSent);

            clock.AdvanceSeconds(7);
            var linktest = await peer.ReadFrameAsync(TimeSpan.FromSeconds(5));
            Assert.Equal((byte)HsmsControlKind.LinktestRequest, linktest.Header.SType);
            Assert.Equal(1, context.Engine.Metrics.LinktestsSent);
        }
    }

    [Fact]
    public async Task MinWorkerThreads_IsRaisedAtStartup()
    {
        ThreadPool.GetMinThreads(out var before, out _);
        var target = Math.Max(before + 4, 16);
        await using var context = new ConnectorTestContext(minWorkerThreads: target);
        ThreadPool.GetMinThreads(out var after, out _);
        Assert.True(after >= target, $"线程池最小工作线程数应提升到 {target}，实际 {after}。");
        await Task.CompletedTask;
    }

    [Fact]
    public void InvalidJitterFractionIsRejected()
    {
        Assert.Throws<ArgumentException>(() => new HsmsConnectorEngine(new ConnectorEngineOptions
        {
            Transport = new InMemoryTransportNetwork(),
            TimerJitterFraction = 1.0,
        }));
    }
}
