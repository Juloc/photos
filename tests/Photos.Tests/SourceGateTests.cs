using Photos.Sources;

namespace Photos.Tests;

/// <summary>The gate to the drive alone: the time limit, no second access while one hangs, and what a late access opened is closed.</summary>
public sealed class SourceGateTests
{
    private sealed class Handle : IDisposable
    {
        public bool Closed;
        public void Dispose() => Closed = true;
    }

    [Fact]
    public async Task A_hung_access_is_given_up_after_the_limit_and_no_second_one_starts()
    {
        var gate = new SourceGate(TimeSpan.FromMilliseconds(200));
        using var let = new ManualResetEventSlim();
        var opened = new Handle();
        var left = new Handle();
        await Assert.ThrowsAsync<SourceUnreachableException>(() => gate.RunAsync(() => { let.Wait(); return opened; }));
        Assert.True(gate.Hung);

        var second = 0;
        await Assert.ThrowsAsync<SourceUnreachableException>(() => gate.RunAsync(() => Interlocked.Increment(ref second)));
        await gate.CloseAsync(left);                          // waits for the drive too
        Assert.Equal(0, second);
        Assert.False(left.Closed);

        let.Set();
        var until = DateTime.UtcNow.AddSeconds(5);
        while (gate.Hung && DateTime.UtcNow < until) await Task.Delay(10);
        Assert.False(gate.Hung);
        Assert.True(opened.Closed);
        Assert.True(left.Closed);
        Assert.Equal(7, await gate.RunAsync(() => 7));
    }

    [Fact]
    public async Task A_fault_of_the_access_is_passed_on_and_the_gate_stays_open()
    {
        var gate = new SourceGate(SourceGate.DefaultLimit);
        Assert.Equal(TimeSpan.FromSeconds(10), gate.Limit);
        await Assert.ThrowsAsync<FileNotFoundException>(() => gate.RunAsync<int>(() => throw new FileNotFoundException()));
        Assert.Equal(1, await gate.RunAsync(() => 1));
    }

    [Theory]
    [InlineData("a.jpg", true)]
    [InlineData("2024/06/a.jpg", true)]
    [InlineData("..", false)]
    [InlineData("../a.jpg", false)]
    [InlineData("a/../../b.jpg", false)]
    [InlineData("/etc/passwd", false)]
    [InlineData("a//b.jpg", false)]
    [InlineData("a/./b.jpg", false)]
    [InlineData("a\0b.jpg", false)]
    [InlineData("", false)]
    public void A_path_below_a_source_never_leaves_it(string path, bool ok) => Assert.Equal(ok, SourcePaths.IsRelative(path));
}
