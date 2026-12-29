using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;

namespace OpenCim.Secs.Connector.Tests;

/// <summary>
/// T5 连接分离测试（需求 §6.2 / §4.5 / §6.5 规则 9、评审 A13、验收用例 14）。
/// </summary>
public sealed class T5Tests
{
    [Fact]
    public async Task 用例14_连续失败100次每次间隔严格不小于T5()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(clock, t5: TimeSpan.FromSeconds(10));
        var options = new ConnectorOptions
        {
            Role = ConnectorRole.Active,
            RemoteEndPoint = ConnectorTestContext.PassiveEndPoint,
            LocalEndPoint = ConnectorTestContext.ActiveEndPoint,
            DeviceId = 42,
        };

        for (var attempt = 0; attempt < 100; attempt++)
        {
            // 没有监听端点：TCP 建链失败，T5 起算于这次尝试结束。
            await Assert.ThrowsAsync<IOException>(
                () => context.Engine.ConnectAsync(options, TestContext.Current.CancellationToken).AsTask());

            var throttled = await Assert.ThrowsAsync<ConnectorConnectThrottledException>(
                () => context.Engine.ConnectAsync(options, TestContext.Current.CancellationToken).AsTask());
            Assert.True(
                throttled.RetryAfter >= TimeSpan.FromSeconds(10),
                $"第 {attempt} 次重试间隔 {throttled.RetryAfter} 小于 T5。");

            clock.AdvanceSeconds(10);
        }

        Assert.Equal(100, context.Engine.Metrics.T5Throttled);
    }

    [Fact]
    public async Task 抖动只允许非负不会缩短间隔()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(
            clock,
            t5: TimeSpan.FromSeconds(10),
            t5Jitter: TimeSpan.FromSeconds(1));

        var options = new ConnectorOptions
        {
            Role = ConnectorRole.Active,
            RemoteEndPoint = ConnectorTestContext.PassiveEndPoint,
            DeviceId = 42,
        };

        await Assert.ThrowsAsync<IOException>(
            () => context.Engine.ConnectAsync(options, TestContext.Current.CancellationToken).AsTask());
        var throttled = await Assert.ThrowsAsync<ConnectorConnectThrottledException>(
            () => context.Engine.ConnectAsync(options, TestContext.Current.CancellationToken).AsTask());
        Assert.True(throttled.RetryAfter >= TimeSpan.FromSeconds(10));
        Assert.True(throttled.RetryAfter <= TimeSpan.FromSeconds(11));
    }

    [Fact]
    public async Task 间隔满足后允许再次尝试()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(clock, t5: TimeSpan.FromSeconds(10));
        var options = new ConnectorOptions
        {
            Role = ConnectorRole.Active,
            RemoteEndPoint = ConnectorTestContext.PassiveEndPoint,
            DeviceId = 42,
        };

        await Assert.ThrowsAsync<IOException>(
            () => context.Engine.ConnectAsync(options, TestContext.Current.CancellationToken).AsTask());
        clock.AdvanceSeconds(10);

        // 间隔已满足：不再抛限流异常，而是再次尝试 TCP 建链（仍然失败，因为没有监听端点）。
        await Assert.ThrowsAsync<IOException>(
            () => context.Engine.ConnectAsync(options, TestContext.Current.CancellationToken).AsTask());
        Assert.Equal(0, context.Engine.Metrics.T5Throttled);
    }
}
