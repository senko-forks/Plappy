using Plappy.Sync;
using Plappy.Windows;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

internal static class WindowScenarios
{
    public static void Countdown()
    {
        Same("0:00", Digits.Time(-1), "no negative time");
        Same("0:01", Digits.Time(.001), "the last fraction of a second still counts");
        Same("1:00", Digits.Time(59.1), "round up across a minute");
        Same(ToldQueue.MaxWait, Digits.Parse(Digits.Time(ToldQueue.MaxWait + 1)), "cap a countdown at the playlist limit");
        Same(90, Digits.Parse(" 1:30 "), "minutes and seconds");
        Same(90, Digits.Parse("90"), "seconds alone");
        foreach (var bad in new[] { "", "-1", "1:60", "1:", ":15", "1:2:3", "0.5", "2147483647:10", "1440:01" })
            Same(null, Digits.Parse(bad), $"reject an invalid wait '{bad}'");
    }

    private sealed class Tile : IDisposable
    {
        public int Disposals;
        public void Dispose() => Interlocked.Increment(ref Disposals);
    }

    public static void Tiles()
    {
        var first = new Tile();
        var second = new Tile();
        var last = new Tile();
        var held = new TaskCompletionSource<Tile?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<Tile?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cache = new TileCache<Tile>((path, _) => path switch
        {
            "first" => held.Task,
            "second" => Task.FromResult<Tile?>(second),
            _ => late.Task,
        }, loading: 1, kept: 1, grace: 2);

        Same(null, cache.Get("first", false, 1), "the first tile starts loading");
        Same(null, cache.Get("blocked", false, 1), "the only slot is busy");
        held.SetResult(first);
        Check(SpinWait.SpinUntil(() => cache.Get("FIRST", false, 1) == first, 5000), "the same path with another case reuses the result");
        Check(SpinWait.SpinUntil(() => cache.Get("second", false, 2) == second, 5000), "the next tile gets the free slot");
        Same(0, first.Disposals, "a recent tile stays available");
        cache.Get("last", false, 5);
        Same(1, first.Disposals, "evict the oldest unused tile");
        cache.Forget("SECOND");
        Same(1, second.Disposals, "forget releases the loaded texture");
        cache.Clear();
        late.SetResult(last);
        Check(SpinWait.SpinUntil(() => Volatile.Read(ref last.Disposals) == 1, 5000), "clear releases a texture that finishes later");
        Same(1, second.Disposals, "clear does not dispose a forgotten texture twice");
    }
}
