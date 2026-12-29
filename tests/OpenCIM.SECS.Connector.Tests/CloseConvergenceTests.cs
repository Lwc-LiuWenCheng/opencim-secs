using OpenCim.Secs.Contracts;
using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;

namespace OpenCim.Secs.Connector.Tests;

/// <summary>
/// t5 findings F6/F7：关闭后状态收敛 NOT_CONNECTED（B9/SM-5），
/// 以及关闭请求受理后不得再迁移 SELECTED（J11）。
/// </summary>
public sealed class CloseConvergenceTests
{
    [Fact]
    public async Task StateAtTcpDisconnectedIsNotConnected()
    {
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        var captured = new StateAtDisconnectSink(context.Engine);
        context.Events.Inner = captured;

        var (activeId, _) = await context.StartPairAsync();
        Assert.True(context.Engine.CloseAsync(activeId).IsSuccess());
        await context.WaitForClosedAsync(activeId);

        Assert.True(captured.Observed, "应观察到 TcpDisconnected。");
        Assert.Equal(HsmsState.NotConnected, captured.State);
    }

    [Fact]
    public async Task CloseRequestedDuringSelectEvaluationNeverTransitionsToSelected()
    {
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        context.Resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = context.DeviceId;
        await context.StartPassiveAsync();
        var (peer, passiveId) = await context.ConnectRawAsync();
        await using (peer)
        {
            // 准入策略在 Select.req 处理中途发起主动断开。
            context.Policy.OnEvaluate = connId => context.Engine.CloseAsync(connId);

            await peer.WriteFrameAsync(new HsmsHeader(
                context.DeviceId, false, 0, 0, 0, (byte)HsmsControlKind.SelectRequest, 11));
            try
            {
                // 关闭可能先于 Select.rsp 写出，读取失败属允许的收敛结果。
                _ = await peer.ReadFrameAsync(TimeSpan.FromSeconds(2));
            }
            catch (Exception ex) when (ex is IOException or TimeoutException)
            {
            }

            await context.WaitForClosedAsync(passiveId);

            Assert.DoesNotContain(
                context.Events.Events,
                e => e.ConnId == passiveId && e.EventType == ConnectorEventType.HsmsSelected);
            var disconnected = context.Events.Events.Single(
                e => e.ConnId == passiveId && e.EventType == ConnectorEventType.TcpDisconnected);
            Assert.Equal(DisconnectReason.ClosedByRequest, disconnected.Reason);
        }
    }

    [Fact]
    public async Task CloseRequestedInNotSelectedIgnoresLateSelectRequest()
    {
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        context.Resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = context.DeviceId;
        await context.StartPassiveAsync();
        var (peer, passiveId) = await context.ConnectRawAsync();
        await using (peer)
        {
            Assert.True(context.Engine.CloseAsync(passiveId).IsSuccess());

            // 关闭请求已受理；此时再收到 Select.req 也不得进入 SELECTED。
            try
            {
                await peer.WriteFrameAsync(new HsmsHeader(
                    context.DeviceId, false, 0, 0, 0, (byte)HsmsControlKind.SelectRequest, 11));
            }
            catch (IOException)
            {
                // 对端已关闭，写入失败是允许的收敛结果。
            }

            await context.WaitForClosedAsync(passiveId);
            Assert.DoesNotContain(
                context.Events.Events,
                e => e.ConnId == passiveId && e.EventType == ConnectorEventType.HsmsSelected);
        }
    }

    /// <summary>在 TcpDisconnected 事件投递时读取连接快照，验证终态已收敛。</summary>
    private sealed class StateAtDisconnectSink(HsmsConnectorEngine engine) : IConnectorEventSink
    {
        public bool Observed { get; private set; }

        public HsmsState State { get; private set; } = HsmsState.NotConnected;

        public void OnEvent(in ConnectorEvent connectorEvent)
        {
            if (connectorEvent.EventType != ConnectorEventType.TcpDisconnected)
            {
                return;
            }

            Observed = true;
            if (engine.TryGetConnectionSnapshot(connectorEvent.ConnId, out var snapshot))
            {
                State = snapshot.State;
            }
        }
    }
}
