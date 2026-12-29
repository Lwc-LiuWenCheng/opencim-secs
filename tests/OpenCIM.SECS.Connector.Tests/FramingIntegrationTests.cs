using OpenCim.Secs.Contracts;
using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;

namespace OpenCim.Secs.Connector.Tests;

public sealed class FramingIntegrationTests
{
    [Fact]
    public async Task Case7_FrameSplitIntoSegments_IsReassembled()
    {
        await using var context = new ConnectorTestContext();
        // 每 3 字节写一次：300 字节的帧被拆成 100 段。
        context.Network.WriteChunkSize = 3;
        var (activeId, passiveId) = await context.StartPairAsync();

        var body = new byte[286];
        for (var i = 0; i < body.Length; i++)
        {
            body[i] = (byte)(i & 0xFF);
        }

        var send = await context.Engine.SendAsync(activeId, stream: 1, function: 1, wBit: true, body: body);
        Assert.Equal(SendStatus.Queued, send.Status);

        var received = await context.Frames.WaitForFrameAsync(f => f.ConnId == passiveId && f.Header.Stream == 1);
        Assert.Equal(body, received.Body);
        Assert.Equal(send.SystemBytes, received.Header.SystemBytes);
    }

    [Fact]
    public async Task Case8_ThreeFramesInOneWrite_AreDeliveredInOrder()
    {
        await using var context = new ConnectorTestContext();
        context.Resolver.Devices[System.Net.IPAddress.Loopback] = 42;
        await context.StartPassiveAsync();

        await using var raw = await context.Network.ConnectAsync(
            ConnectorTestContext.PassiveEndPoint,
            localEndPoint: null,
            CancellationToken.None);
        var connected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpConnected);

        await raw.WriteFrameAsync(new HsmsHeader(42, false, 0, 0, 0, (byte)HsmsControlKind.SelectRequest, 1));
        var response = await raw.ReadFrameAsync();
        Assert.Equal(0, (int)response.Header.Function);

        var first = HsmsHeaderCodec.BuildFrame(new HsmsHeader(42, true, 1, 1, 0, 0, 0x101), [0x0A]);
        var second = HsmsHeaderCodec.BuildFrame(new HsmsHeader(42, true, 2, 1, 0, 0, 0x102), [0x0B, 0x0C]);
        var third = HsmsHeaderCodec.BuildFrame(new HsmsHeader(42, false, 3, 2, 0, 0, 0x103), [0x0D, 0x0E, 0x0F]);
        var combined = first.Concat(second).Concat(third).ToArray();

        // 一次 WriteAsync 写入三帧（粘包）。
        await raw.WriteAsync(combined, CancellationToken.None);

        var one = await context.Frames.WaitForFrameAsync(f => f.ConnId == connected.ConnId && f.Header.Stream == 1);
        var two = await context.Frames.WaitForFrameAsync(f => f.ConnId == connected.ConnId && f.Header.Stream == 2);
        var three = await context.Frames.WaitForFrameAsync(f => f.ConnId == connected.ConnId && f.Header.Stream == 3);
        Assert.Equal(new byte[] { 0x0A }, one.Body);
        Assert.Equal(new byte[] { 0x0B, 0x0C }, two.Body);
        Assert.Equal(new byte[] { 0x0D, 0x0E, 0x0F }, three.Body);

        var streams = context.Frames.Frames
            .Where(f => f.ConnId == connected.ConnId)
            .Select(f => (int)f.Header.Stream)
            .ToArray();
        Assert.Equal(new[] { 1, 2, 3 }, streams);
    }
}
