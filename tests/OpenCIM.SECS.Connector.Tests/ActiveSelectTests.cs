using OpenCim.Secs.Contracts;
using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;

namespace OpenCim.Secs.Connector.Tests;

public sealed class ActiveSelectTests
{
    [Fact]
    public async Task Case3_NonZeroSelectResponse_DisconnectsWithSelectRejected()
    {
        await using var context = new ConnectorTestContext();
        await using var rawListener = await context.Network.ListenAsync(
            ConnectorTestContext.PassiveEndPoint,
            CancellationToken.None);
        var activeId = await context.ConnectActiveAsync();
        await using var server = await rawListener.AcceptAsync(CancellationToken.None);

        var selectRequest = await server.ReadFrameAsync();
        Assert.Equal((byte)HsmsControlKind.SelectRequest, selectRequest.Header.SType);
        Assert.Equal(42, selectRequest.Header.SessionId);

        await server.WriteFrameAsync(new HsmsHeader(
            42,
            false,
            0,
            (byte)SelectStatus.ConnectionNotReady,
            0,
            (byte)HsmsControlKind.SelectResponse,
            selectRequest.Header.SystemBytes));

        var disconnected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, activeId);
        Assert.Equal(DisconnectReason.SelectRejected, disconnected.Reason);
        Assert.Equal(1, context.Policy.RejectCount);
        Assert.Equal(1, context.Engine.Metrics.SelectRejections);
        Assert.DoesNotContain(context.Events.Events, e => e.EventType == ConnectorEventType.HsmsSelected);
    }

    [Fact]
    public async Task Case3_KeepConnectedPolicy_StaysNotSelected()
    {
        await using var context = new ConnectorTestContext();
        context.Policy.RejectAction = SelectRejectAction.KeepConnected;
        await using var rawListener = await context.Network.ListenAsync(
            ConnectorTestContext.PassiveEndPoint,
            CancellationToken.None);
        var activeId = await context.ConnectActiveAsync();
        await using var server = await rawListener.AcceptAsync(CancellationToken.None);

        var selectRequest = await server.ReadFrameAsync();
        await server.WriteFrameAsync(new HsmsHeader(
            42,
            false,
            0,
            (byte)SelectStatus.ConnectionNotReady,
            0,
            (byte)HsmsControlKind.SelectResponse,
            selectRequest.Header.SystemBytes));

        await ConnectorTestContext.WaitUntilAsync(
            () => context.Policy.RejectCount == 1,
            "等待策略处置非 0 Select.rsp 超时");

        Assert.True(context.Engine.TryGetConnectionSnapshot(activeId, out var snapshot));
        Assert.Equal(HsmsState.NotSelected, snapshot.State);
        Assert.Equal((byte)SelectStatus.ConnectionNotReady, snapshot.LastSelectStatus);
        Assert.False(snapshot.CloseRequested);

        Assert.Equal(CloseResult.Accepted, context.Engine.CloseAsync(activeId));
        await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, activeId);
    }

    [Fact]
    public async Task SelectResponseSessionIdMismatch_Disconnects()
    {
        await using var context = new ConnectorTestContext();
        await using var rawListener = await context.Network.ListenAsync(
            ConnectorTestContext.PassiveEndPoint,
            CancellationToken.None);
        var activeId = await context.ConnectActiveAsync();
        await using var server = await rawListener.AcceptAsync(CancellationToken.None);

        var selectRequest = await server.ReadFrameAsync();
        await server.WriteFrameAsync(new HsmsHeader(
            7,
            false,
            0,
            0,
            0,
            (byte)HsmsControlKind.SelectResponse,
            selectRequest.Header.SystemBytes));

        var disconnected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, activeId);
        Assert.Equal(DisconnectReason.SelectRejected, disconnected.Reason);
    }
}
