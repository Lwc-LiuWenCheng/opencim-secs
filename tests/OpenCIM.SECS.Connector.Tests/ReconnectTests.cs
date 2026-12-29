using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;

namespace OpenCim.Secs.Connector.Tests;

/// <summary>M6 重连策略与 ClosedByRequest 语义（需求 §2.4/LC-9 / 用例 65）。</summary>
public sealed class ReconnectTests
{
    [Fact]
    public async Task Case65_ClosedByRequestNeverReconnects()
    {
        await using var context = new ConnectorTestContext(
            t5: TimeSpan.Zero,
            reconnectPolicy: new FixedIntervalReconnectPolicy(TimeSpan.FromMilliseconds(50), maxAttempts: 100));

        var (activeId, _) = await context.StartPairAsync();
        var opened = context.Engine.Metrics.ConnectionsOpened;
        Assert.Equal(2, opened);

        Assert.Equal(CloseResult.Accepted, context.Engine.CloseAsync(activeId));
        await context.WaitForClosedAsync(activeId);
        await context.WaitForConnectionGoneAsync(activeId);

        // 即使策略会重连，ClosedByRequest 也必须被识别为「不重连」（LC-9/J10）。
        await Task.Delay(500);
        Assert.Equal(opened, context.Engine.Metrics.ConnectionsOpened);
        Assert.Empty(context.Engine.GetConnectionSnapshots());
    }

    [Fact]
    public async Task PeerCloseTriggersReconnectWhenPolicyAllows()
    {
        await using var context = new ConnectorTestContext(
            t5: TimeSpan.Zero,
            reconnectPolicy: new FixedIntervalReconnectPolicy(TimeSpan.FromMilliseconds(50), maxAttempts: 100));

        var (_, passiveId) = await context.StartPairAsync();
        var opened = context.Engine.Metrics.ConnectionsOpened;

        // 对端主动断开：ACTIVE 侧按 PeerClosed 收敛，然后由策略重连。
        Assert.Equal(CloseResult.Accepted, context.Engine.CloseAsync(passiveId));
        await context.WaitForClosedAsync(passiveId);

        await ConnectorTestContext.WaitUntilAsync(
            () => context.Engine.Metrics.ConnectionsOpened >= opened + 2 &&
                  context.Engine.GetConnectionSnapshots().Count(s => s.State == HsmsState.Selected) == 2,
            "等待 ACTIVE 侧自动重连并重新 Selected 超时",
            TimeSpan.FromSeconds(10));

        // 收尾：主动关闭重连后的连接，不得再触发重连。
        var activeAfter = context.Engine.GetConnectionSnapshots().Single(s => s.Role == ConnectorRole.Active).ConnId;
        Assert.Equal(CloseResult.Accepted, context.Engine.CloseAsync(activeAfter));
        await context.WaitForClosedAsync(activeAfter);
        var afterClose = context.Engine.Metrics.ConnectionsOpened;
        await Task.Delay(400);
        Assert.Equal(afterClose, context.Engine.Metrics.ConnectionsOpened);
    }

    [Fact]
    public async Task NoReconnectPolicyKeepsConnectionClosed()
    {
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        var (_, passiveId) = await context.StartPairAsync();
        var opened = context.Engine.Metrics.ConnectionsOpened;

        Assert.Equal(CloseResult.Accepted, context.Engine.CloseAsync(passiveId));
        await context.WaitForClosedAsync(passiveId);

        await Task.Delay(300);
        Assert.Equal(opened, context.Engine.Metrics.ConnectionsOpened);
        Assert.DoesNotContain(context.Engine.GetConnectionSnapshots(), s => s.State == HsmsState.Selected);
    }
}
