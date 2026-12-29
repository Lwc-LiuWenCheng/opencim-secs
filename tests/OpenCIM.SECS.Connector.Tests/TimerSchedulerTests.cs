using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;

namespace OpenCim.Secs.Connector.Tests;

/// <summary>
/// 超时调度器单测（需求 §4.2、评审 A1–A11/A14/A21/A26、验收用例 19/21/24/26）。
/// </summary>
public sealed class TimerSchedulerTests
{
    [Fact]
    public void 每个调度器只有一个定时器()
    {
        var clock = new ManualTimeProvider();
        using var scheduler = new TimeoutScheduler(clock, (_, _) => { });

        Assert.Equal(1, scheduler.TimerCount);
        Assert.Equal(1, clock.CreatedTimerCount);
    }

    [Fact]
    public void 登记后推进时钟触发一次到期回调()
    {
        var clock = new ManualTimeProvider();
        var fired = new List<(ConnectorTimeoutKind Kind, uint Reference)>();
        using var scheduler = new TimeoutScheduler(clock, (kind, reference) => fired.Add((kind, reference)));

        Assert.True(scheduler.TryArm(ConnectorTimeoutKind.InterCharacter, 0, TimeSpan.FromSeconds(5), out var error));
        Assert.Equal(ConnectorTimeoutError.None, error);
        Assert.Equal(1 << (int)ConnectorTimeoutKind.InterCharacter, scheduler.ArmedMask);

        clock.AdvanceSeconds(4);
        Assert.Empty(fired);

        clock.AdvanceSeconds(1);
        Assert.Single(fired);
        Assert.Equal(ConnectorTimeoutKind.InterCharacter, fired[0].Kind);
        Assert.Equal(1, scheduler.WakeupCount);
        Assert.Equal(0, scheduler.ArmedMask);
    }

    [Fact]
    public void T8重置不触发定时器Change()
    {
        // 评审 A14：每消费新字节重置截止时刻，但不得触发 ITimer.Change。
        var clock = new ManualTimeProvider();
        using var scheduler = new TimeoutScheduler(clock, (_, _) => { });
        Assert.True(scheduler.TryArm(ConnectorTimeoutKind.InterCharacter, 0, TimeSpan.FromSeconds(5), out _));
        var changes = scheduler.ChangeCount;

        for (var i = 0; i < 4; i++)
        {
            clock.AdvanceSeconds(1);
            scheduler.Touch(ConnectorTimeoutKind.InterCharacter, 0, TimeSpan.FromSeconds(5));
        }

        Assert.Equal(changes, scheduler.ChangeCount);
        Assert.Equal(0, scheduler.WakeupCount);
    }

    [Fact]
    public void 取消后立即重排且不产生空唤醒()
    {
        // 评审 A4 / 用例 21：Cancel 后推进远期时间不得有空唤醒。
        var clock = new ManualTimeProvider();
        var fired = 0;
        using var scheduler = new TimeoutScheduler(clock, (_, _) => fired++);
        Assert.True(scheduler.TryArm(ConnectorTimeoutKind.NotSelected, 0, TimeSpan.FromSeconds(10), out _));

        scheduler.Cancel(ConnectorTimeoutKind.NotSelected, 0);
        var changesAfterCancel = scheduler.ChangeCount;
        clock.AdvanceSeconds(1000);

        Assert.Equal(0, fired);
        Assert.Equal(0, scheduler.WakeupCount);
        Assert.Equal(changesAfterCancel, scheduler.ChangeCount);
    }

    [Fact]
    public void 并发控制事务各自按SystemBytes独立到期()
    {
        // 评审 A9 / 用例 24：T6 按 SystemBytes 管理，槽位只指向最早到期者。
        var clock = new ManualTimeProvider();
        var fired = new List<uint>();
        using var scheduler = new TimeoutScheduler(
            clock,
            (kind, reference) =>
            {
                if (kind == ConnectorTimeoutKind.ControlTransaction)
                {
                    fired.Add(reference);
                }
            });

        Assert.True(scheduler.TryArm(ConnectorTimeoutKind.ControlTransaction, 0x11, TimeSpan.FromSeconds(5), out _));
        Assert.True(scheduler.TryArm(ConnectorTimeoutKind.ControlTransaction, 0x22, TimeSpan.FromSeconds(8), out _));
        Assert.Equal(2, scheduler.ControlTransactionCount);

        clock.AdvanceSeconds(5);
        Assert.Equal([0x11u], fired);
        Assert.Equal(1, scheduler.ControlTransactionCount);

        clock.AdvanceSeconds(3);
        Assert.Equal([0x11u, 0x22u], fired);
        Assert.Equal(0, scheduler.ControlTransactionCount);
        Assert.Equal(0, scheduler.ArmedMask);
    }

    [Fact]
    public void 事务表溢出返回明确错误并计数()
    {
        // 评审 A10 / 用例 26。
        var clock = new ManualTimeProvider();
        using var scheduler = new TimeoutScheduler(clock, (_, _) => { });
        for (uint i = 1; i <= TimeoutScheduler.MaxControlTransactions; i++)
        {
            Assert.True(scheduler.TryArm(ConnectorTimeoutKind.ControlTransaction, i, TimeSpan.FromSeconds(5), out _));
        }

        Assert.False(scheduler.TryArm(ConnectorTimeoutKind.ControlTransaction, 99, TimeSpan.FromSeconds(5), out var error));
        Assert.Equal(ConnectorTimeoutError.Overflow, error);
        Assert.Equal(1, scheduler.OverflowCount);
    }

    [Fact]
    public void 同一单值槽被不同引用占用时返回溢出()
    {
        var clock = new ManualTimeProvider();
        using var scheduler = new TimeoutScheduler(clock, (_, _) => { });
        Assert.True(scheduler.TryArm(ConnectorTimeoutKind.LinktestIdle, 0, TimeSpan.FromSeconds(15), out _));

        Assert.False(scheduler.TryArm(ConnectorTimeoutKind.LinktestIdle, 7, TimeSpan.FromSeconds(15), out var error));
        Assert.Equal(ConnectorTimeoutError.Overflow, error);
    }

    [Fact]
    public void 重复Resync不产生多余Change()
    {
        // 评审 A5/A3：状态迁移末尾重排应幂等。
        var clock = new ManualTimeProvider();
        using var scheduler = new TimeoutScheduler(clock, (_, _) => { });
        Assert.True(scheduler.TryArm(ConnectorTimeoutKind.NotSelected, 0, TimeSpan.FromSeconds(10), out _));
        var changes = scheduler.ChangeCount;

        scheduler.Resync();
        scheduler.Resync();
        scheduler.Resync();

        Assert.Equal(changes, scheduler.ChangeCount);
    }

    [Fact]
    public void CancelAll后推进时钟不再唤醒()
    {
        var clock = new ManualTimeProvider();
        var fired = 0;
        using var scheduler = new TimeoutScheduler(clock, (_, _) => fired++);
        Assert.True(scheduler.TryArm(ConnectorTimeoutKind.ControlTransaction, 1, TimeSpan.FromSeconds(5), out _));
        Assert.True(scheduler.TryArm(ConnectorTimeoutKind.LinktestIdle, 0, TimeSpan.FromSeconds(15), out _));

        scheduler.CancelAll();
        clock.AdvanceSeconds(100);

        Assert.Equal(0, fired);
        Assert.Equal(0, scheduler.ArmedMask);
    }

    [Fact]
    public void 关闭后登记返回Disposed()
    {
        var clock = new ManualTimeProvider();
        var scheduler = new TimeoutScheduler(clock, (_, _) => { });
        scheduler.Dispose();

        Assert.False(scheduler.TryArm(ConnectorTimeoutKind.InterCharacter, 0, TimeSpan.FromSeconds(1), out var error));
        Assert.Equal(ConnectorTimeoutError.Disposed, error);
    }
}
