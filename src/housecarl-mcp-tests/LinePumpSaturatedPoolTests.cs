using Xunit;

namespace HousecarlMcpTests;

/// <summary>
/// <see cref="LinePump"/> under a thread pool with every thread busy. Serial: the test fills the shared pool on
/// purpose, which would delay every parallel test's pool work beside it.
/// </summary>
[Collection(SerialCollection.Name)]
public sealed class LinePumpSaturatedPoolTests
{
    /// <summary>
    /// A line already on the stream is handed over at once even when every pool thread is busy. A reader started
    /// as pool work waits behind the backlog, and the pool adds threads too slowly to reach it inside 5 s.
    /// </summary>
    [Fact]
    [Trait("tier", "unit")]
    public void AnAlreadyPresentLineIsTakenAtOnceWhileThePoolIsSaturated()
    {
        var release = new ManualResetEventSlim(false);   // not disposed: queued blockers still wait on it after the test
        try
        {
            for (int i = ThreadPool.ThreadCount + 64; i > 0; i--)
                ThreadPool.QueueUserWorkItem(_ => release.Wait(TimeSpan.FromSeconds(30)));

            using var reader = new StringReader("only\n");
            using var pump = new LinePump(reader);

            Assert.True(pump.TryTake(TimeSpan.FromSeconds(5), out var only));
            Assert.Equal("only", only);
        }
        finally { release.Set(); }
    }
}
