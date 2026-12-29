using System.Net;
using OpenCim.Secs.Contracts;
using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;

namespace OpenCim.Secs.Connector.Tests;

public sealed class PassiveSelectTests
{
    [Theory]
    [InlineData(SelectStatus.AlreadyActive, 1)]
    [InlineData(SelectStatus.ConnectionNotReady, 2)]
    [InlineData(SelectStatus.ConnectExhaust, 3)]
    public async Task Case2_PolicyRejectStatusIsReportedThenDisconnected(SelectStatus status, byte expectedFunction)
    {
        await using var context = new ConnectorTestContext();
        context.Resolver.Devices[IPAddress.Loopback] = 42;
        context.Policy.NextSelectStatus = status;
        await context.StartPassiveAsync();

        var (raw, passiveId) = await ConnectRawAsync(context);
        await raw.WriteFrameAsync(SelectRequest(42, 0x11));

        var response = await raw.ReadFrameAsync();
        Assert.Equal((byte)HsmsControlKind.SelectResponse, response.Header.SType);
        Assert.Equal(expectedFunction, response.Header.Function);
        Assert.Equal(42, response.Header.SessionId);
        Assert.Equal(0x11u, response.Header.SystemBytes);

        // SR-4：作为应答方回非 0 状态码后仍须断链。
        var disconnected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, passiveId);
        Assert.Equal(DisconnectReason.SelectRejected, disconnected.Reason);
        Assert.DoesNotContain(context.Events.Events, e => e.EventType == ConnectorEventType.HsmsSelected);
        Assert.Equal(1, context.Policy.EvaluateCount);
        await raw.DisposeAsync();
    }

    [Fact]
    public async Task Case51_MatchedDevice_SelectsAndCachesResolution()
    {
        await using var context = new ConnectorTestContext();
        context.Resolver.Devices[IPAddress.Loopback] = 42;
        await context.StartPassiveAsync();

        var (raw, passiveId) = await ConnectRawAsync(context);
        await raw.WriteFrameAsync(SelectRequest(42, 0x21));

        var response = await raw.ReadFrameAsync();
        Assert.Equal(0, (int)response.Header.Function);

        var selected = await context.Events.WaitForEventAsync(ConnectorEventType.HsmsSelected, passiveId);
        Assert.Equal(42, selected.SessionId);
        Assert.Equal(1, context.Resolver.CallCount);

        Assert.True(context.Engine.TryGetConnectionSnapshot(passiveId, out var snapshot));
        Assert.Equal(HsmsState.Selected, snapshot.State);
        Assert.Equal((ushort)42, snapshot.SessionId);

        // B2：PASSIVE 禁止发 Select.req。
        Assert.Equal(0, snapshot.SelectRequestsSent);
        Assert.Equal(1, snapshot.SelectResponsesSent);
        await raw.DisposeAsync();
    }

    [Fact]
    public async Task Case52_UnregisteredIp_RejectedWith128()
    {
        await using var context = new ConnectorTestContext();
        await context.StartPassiveAsync();

        var (raw, passiveId) = await ConnectRawAsync(context);
        await raw.WriteFrameAsync(SelectRequest(42, 0x31));

        var response = await raw.ReadFrameAsync();
        Assert.Equal(SelectStatusCodes.IpUnregistered, response.Header.Function);

        var disconnected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, passiveId);
        Assert.Equal(DisconnectReason.SelectRejected, disconnected.Reason);
        Assert.Equal(1, context.Resolver.CallCount);
        await raw.DisposeAsync();
    }

    [Fact]
    public async Task Case53_DeviceIdMismatch_RejectedWith129()
    {
        await using var context = new ConnectorTestContext();
        context.Resolver.Devices[IPAddress.Loopback] = 7;
        await context.StartPassiveAsync();

        var (raw, passiveId) = await ConnectRawAsync(context);
        await raw.WriteFrameAsync(SelectRequest(42, 0x41));

        var response = await raw.ReadFrameAsync();
        Assert.Equal(SelectStatusCodes.DeviceIdMismatch, response.Header.Function);

        var disconnected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, passiveId);
        Assert.Equal(DisconnectReason.SelectRejected, disconnected.Reason);
        await raw.DisposeAsync();
    }

    [Fact]
    public async Task Case55_LinktestSessionId_RejectedWith129WithoutResolver()
    {
        await using var context = new ConnectorTestContext();
        context.Resolver.Devices[IPAddress.Loopback] = 42;
        await context.StartPassiveAsync();

        var (raw, passiveId) = await ConnectRawAsync(context);
        await raw.WriteFrameAsync(SelectRequest(0xFFFF, 0x51));

        var response = await raw.ReadFrameAsync();
        Assert.Equal(SelectStatusCodes.DeviceIdMismatch, response.Header.Function);

        var disconnected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, passiveId);
        Assert.Equal(DisconnectReason.SelectRejected, disconnected.Reason);
        Assert.Equal(0, context.Resolver.CallCount);
        await raw.DisposeAsync();
    }

    [Fact]
    public async Task Case54_ResolverFailure_IsContainedAndRejectedWith128()
    {
        await using var context = new ConnectorTestContext();
        context.Resolver.Throw = true;
        await context.StartPassiveAsync();

        var (raw, passiveId) = await ConnectRawAsync(context);
        await raw.WriteFrameAsync(SelectRequest(42, 0x61));

        var response = await raw.ReadFrameAsync();
        Assert.Equal(SelectStatusCodes.IpUnregistered, response.Header.Function);

        var disconnected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, passiveId);
        Assert.Equal(DisconnectReason.SelectRejected, disconnected.Reason);
        Assert.Equal(1, context.Engine.Metrics.ResolverFailures);
        await raw.DisposeAsync();
    }

    private static HsmsHeader SelectRequest(ushort sessionId, uint systemBytes) =>
        new(sessionId, false, 0, 0, 0, (byte)HsmsControlKind.SelectRequest, systemBytes);

    private static async Task<(ITransportConnection Raw, long PassiveId)> ConnectRawAsync(ConnectorTestContext context)
    {
        var raw = await context.Network.ConnectAsync(
            ConnectorTestContext.PassiveEndPoint,
            localEndPoint: null,
            CancellationToken.None);
        var connected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpConnected);
        return (raw, connected.ConnId);
    }
}
