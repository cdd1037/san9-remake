using San9.Content.Images;
using San9.Rendering;

namespace San9.Client.Godot.Tests;

public sealed class TextureCacheTests
{
    [Fact]
    public void MixedResolutionPortraitViewsShareOneTexturePerMotherImage()
    {
        var portraits = new[] { 240, 512, 1024 }.Select((size, id) =>
            new PortraitDefinition(id, new($"portrait/{id}", $"{id}.png", size, size, 3), new(38d / 240, 0), new(70d / 240, 30d / 240))).ToArray();
        var loads = new System.Collections.Concurrent.ConcurrentDictionary<ImageFile, int>();
        var uploads = new Dictionary<ImageFile, int>();
        using var cache = new TextureCache<Gpu>((file, _) =>
        {
            loads.AddOrUpdate(file, 1, (_, count) => count + 1);
            return new(file.Width, file.Height, file.Channels, new byte[file.Width * file.Height * file.Channels]);
        }, (file, _) =>
        {
            uploads[file] = uploads.GetValueOrDefault(file) + 1;
            return new(file.Width);
        }, _ => { });
        var leases = portraits.SelectMany(p => Enum.GetValues<PortraitView>().Select(v => cache.Acquire([p.GetView(v).File]))).ToArray();
        try
        {
            Until(cache, () => leases.All(lease => lease.IsReady));
            Assert.Equal(portraits.Length, cache.Count);
            Assert.Equal(portraits.Sum(p => (long)p.Image.Width * p.Image.Height * p.Image.File.Channels), cache.Bytes);
            foreach (var portrait in portraits)
            {
                Assert.Equal(1, loads[portrait.Image.File]);
                Assert.Equal(1, uploads[portrait.Image.File]);
                Assert.Equal(portrait.Image.Width, cache.Get(portrait.Image.File).Value);
            }
        }
        finally { foreach (var lease in leases) lease.Dispose(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RetiredCompletionKeepsItsReservationAndCannotAffectReacquiredResource(bool fail)
    {
        using var gate = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        int loads = 0, uploads = 0;
        CancellationToken retiredToken = default;
        var released = new List<Gpu>();
        PngImage Load(CancellationToken token)
        {
            if (Interlocked.Increment(ref loads) != 1) return Pixel(2);
            retiredToken = token;
            entered.Set();
            gate.Wait(); // A loader may ignore cancellation, then complete or fail late.
            if (fail) throw new IOException("retired load failed");
            return Pixel(1);
        }
        var key = File("same");
        using var cache = new TextureCache<Gpu>((_, token) => Load(token),
            (_, p) => { uploads++; return new(p.Pixels[0]); }, released.Add);
        using var old = cache.Acquire([key]);
        cache.Pump();
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            long reservation = cache.PendingBytes;
            old.Dispose(); old.Dispose();
            Assert.True(retiredToken.IsCancellationRequested);
            using var current = cache.Acquire([key]);
            Until(cache, () => current.IsReady);
            Assert.Equal(reservation, cache.PendingBytes);
            Assert.Equal(1, uploads);
            gate.Set();
            Until(cache, () => cache.PendingBytes == 0);
            Assert.Null(current.Error);
            Assert.Equal(2, cache.Get(key).Value);
            Assert.Equal(1, uploads);
            cache.Dispose(); cache.Dispose(); current.Dispose();
            Assert.Equal(2, Assert.Single(released).Value);
            Assert.Equal(0, cache.PendingBytes);
        }
        finally { gate.Set(); }
    }

    [Fact]
    public void FailedAcquireDoesNotRetainRequestsOrPins()
    {
        using var cache = new TextureCache<Gpu>((_, _) => Pixel(), (_, _) => new(1), _ => { }, budget: 0);
        var file = File("ready");
        using (var ready = cache.Acquire([file])) Until(cache, () => ready.IsReady);
        IEnumerable<ImageFile> Broken()
        {
            yield return file;
            throw new InvalidDataException("broken catalog");
        }
        Assert.Throws<InvalidDataException>(() => cache.Acquire(Broken()));
        cache.Pump();
        Assert.Equal(0, cache.PinnedBytes);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void FailedDemandCanRetryWithTheSameLeaseWithoutReloadingReadyImages()
    {
        int attempts = 0, readyLoads = 0;
        var broken = File("broken"); var ready = File("ready");
        using var cache = new TextureCache<Gpu>((file, _) =>
        {
            if (file == broken && Interlocked.Increment(ref attempts) == 1) throw new IOException("transient");
            if (file == ready) Interlocked.Increment(ref readyLoads);
            return Pixel();
        }, (_, _) => new(1), _ => { });
        using var lease = cache.Acquire([broken, ready]);
        Until(cache, () => lease.Error is not null && cache.Contains(ready));
        Assert.False(lease.IsReady);
        cache.RetryFailed([broken, ready]);
        Until(cache, () => lease.IsReady);
        Assert.Null(lease.Error); Assert.Equal(2, attempts); Assert.Equal(1, readyLoads);
    }
    private sealed record Gpu(int Value);
    private static ImageFile File(string name, int width = 1, int height = 1) => new(name, width, height, 4);
    private static PngImage Pixel(byte value = 7) => new(1, 1, 4, [value, 0, 0, 255]);
    private static void Until(TextureCache<Gpu> cache, Func<bool> condition)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            cache.Pump();
            if (watch.Elapsed.TotalSeconds > 5) throw new TimeoutException("Texture cache did not settle.");
            Thread.Sleep(1);
        }
    }
    [Fact]
    public void QueuedDemandOvertakesPrefetchAndCancelledEntriesNeverDecode()
    {
        using var firstGate = new ManualResetEventSlim();
        using var secondGate = new ManualResetEventSlim();
        using var entered = new CountdownEvent(2);
        using var finished = new CountdownEvent(2);
        var decoded = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var cache = new TextureCache<Gpu>((file, token) =>
        {
            if (file.Path is "first" or "second")
            {
                entered.Signal();
                (file.Path == "first" ? firstGate : secondGate).Wait(token);
            }
            else { decoded.Enqueue(file.Path); finished.Signal(); }
            return Pixel();
        }, (_, _) => new(1), _ => { });
        using var blockers = cache.Acquire([File("first"), File("second")]);
        cache.Pump();
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            using var low = cache.Acquire([File("low")], true);
            using var promoted = cache.Acquire([File("promoted")], true);
            var cancelled = cache.Acquire([File("cancelled")], true);
            cache.Pump();
            cancelled.Dispose();
            using var demand = cache.Acquire([File("promoted")]);
            firstGate.Set();
            Assert.True(finished.Wait(TimeSpan.FromSeconds(5)));
            Assert.Equal(new[] { "promoted", "low" }, decoded.ToArray());
            secondGate.Set();
            Until(cache, () => demand.IsReady && low.IsReady && cache.PendingBytes == 0);
            Assert.False(cache.Contains(File("cancelled")));
        }
        finally { firstGate.Set(); secondGate.Set(); }
    }
    [Fact]
    public void SharedRequestsUploadOnceAndReleaseDecodedQueue()
    {
        int reads = 0, uploads = 0;
        using var cache = new TextureCache<Gpu>((_, _) => { Interlocked.Increment(ref reads); return Pixel(); },
            (_, p) => { uploads++; return new(p.Pixels[0]); }, _ => { });
        using var first = cache.Acquire([File("page")]); using var second = cache.Acquire([File("page")]);
        Until(cache, () => first.IsReady && second.IsReady);
        Assert.Equal(1, reads); Assert.Equal(1, uploads); Assert.Equal(4, cache.PinnedBytes);
        Assert.Equal(0, cache.PendingBytes); Assert.Equal(7, cache.Get(File("page")).Value);
    }
    [Fact]
    public void GpuCacheDoesNotRetainDecodedPixelsAfterUpload()
    {
        WeakReference<byte[]>? decoded = null;
        using var cache = new TextureCache<Gpu>((_, _) => { var image = Pixel(); decoded = new(image.Pixels); return image; }, (_, p) => new(p.Pixels[0]), _ => { });
        using var lease = cache.Acquire([File("portrait")]); Until(cache, () => lease.IsReady);
        Until(cache, () => { GC.Collect(); GC.WaitForPendingFinalizers(); return !decoded!.TryGetTarget(out _); });
        Assert.True(lease.IsReady); Assert.Equal(0, cache.PendingBytes);
    }
    [Fact]
    public void SharedUserSurvivesCancellationAndLastUserCancelsWorker()
    {
        using var gate = new ManualResetEventSlim();
        int uploads = 0;
        using var cache = new TextureCache<Gpu>((_, token) => { gate.Wait(token); return Pixel(); }, (_, _) => { uploads++; return new(1); }, _ => { });
        var first = cache.Acquire([File("shared")]); using var second = cache.Acquire([File("shared")]);
        cache.Pump(); first.Dispose(); gate.Set(); Until(cache, () => second.IsReady); Assert.Equal(1, uploads);
        gate.Reset(); var cancelled = cache.Acquire([File("cancelled")]); cache.Pump(); cancelled.Dispose();
        Until(cache, () => cache.PendingBytes == 0); Assert.Equal(1, uploads); Assert.False(cache.Contains(File("cancelled")));
    }
    [Fact]
    public void FailureDoesNotRetryUntilNewRequestAndDoesNotPoisonOtherPages()
    {
        int attempts = 0;
        using var cache = new TextureCache<Gpu>((file, _) => file.Path == "bad" && Interlocked.Increment(ref attempts) == 1 ? throw new InvalidDataException("broken") : Pixel(),
            (_, _) => new(1), _ => { });
        var bad = cache.Acquire([File("bad")]); using var good = cache.Acquire([File("good")]);
        Until(cache, () => bad.Error is not null && good.IsReady);
        for (int i = 0; i < 10; i++) cache.Pump(); Assert.Equal(1, attempts);
        bad.Dispose(); using var retry = cache.Acquire([File("bad")]); Until(cache, () => retry.IsReady); Assert.Equal(2, attempts);
    }
    [Fact]
    public void ByteBudgetProtectsUsersAndEvictsIdlePages()
    {
        var released = new List<Gpu>();
        using var cache = new TextureCache<Gpu>((_, _) => Pixel(), (_, _) => new(1), released.Add, budget: 4);
        var a = cache.Acquire([File("a")]); var b = cache.Acquire([File("b")]); Until(cache, () => a.IsReady && b.IsReady);
        Assert.Equal(8, cache.Bytes); Assert.Empty(released);
        a.Dispose(); cache.Pump(); Assert.False(cache.Contains(File("a"))); Assert.True(b.IsReady);
        Assert.Single(released); b.Dispose();
    }
    [Fact]
    public void DecodeBackpressureReservesBeforeWorkersStart()
    {
        using var gate = new ManualResetEventSlim();
        using var cache = new TextureCache<Gpu>((_, token) => { gate.Wait(token); return Pixel(); }, (_, _) => new(1), _ => { });
        using var lease = cache.Acquire(Enumerable.Range(0, 8).Select(i => File(i.ToString(), 2048, 2048)));
        cache.Pump(); Assert.Equal(32L * 1024 * 1024, cache.PendingBytes);
        cache.Pump(); Assert.Equal(32L * 1024 * 1024, cache.PendingBytes);
    }
    [Fact]
    public void DisposalPreventsLateUploadEvenWhenDecoderIgnoresCancellation()
    {
        using var gate = new ManualResetEventSlim(); using var entered = new ManualResetEventSlim();
        int uploads = 0;
        var cache = new TextureCache<Gpu>((_, _) => { entered.Set(); gate.Wait(); return Pixel(); }, (_, _) => { uploads++; return new(1); }, _ => { });
        var lease = cache.Acquire([File("late")]); cache.Pump(); Assert.True(entered.Wait(3000));
        cache.Dispose(); gate.Set(); lease.Dispose(); cache.Pump(); Assert.Equal(0, uploads); Assert.Equal(0, cache.PendingBytes);
    }
    [Fact]
    public void LatestSelectionAndCloseCannotBeOverwrittenByLateCompletion()
    {
        using var gate = new ManualResetEventSlim(); using var started = new ManualResetEventSlim();
        using var cache = new TextureCache<Gpu>((file, _) => { if (file.Path == "old") { started.Set(); gate.Wait(); } return Pixel(); }, (_, _) => new(1), _ => { });
        using var selection = new ResourceSelection<TextureCache<Gpu>.Lease>();
        selection.Select("old", key => cache.Acquire([File(key)])); cache.Pump(); Assert.True(started.Wait(3000));
        selection.Select("new", key => cache.Acquire([File(key)])); Until(cache, () => selection.Current!.IsReady);
        gate.Set(); Until(cache, () => cache.PendingBytes == 0);
        Assert.Equal("new", selection.Key); Assert.False(cache.Contains(File("old")));
        selection.Dispose(); Assert.Null(selection.Current); cache.Pump(); Assert.Equal(0, cache.PinnedBytes);
    }
    [Fact]
    public void PrefetchCannotExceedBudgetButDemandMayPinMoreThanBudget()
    {
        using var cache = new TextureCache<Gpu>((_, _) => Pixel(), (_, _) => new(1), _ => { }, budget: 4);
        using var resident = cache.Acquire([File("resident")]); Until(cache, () => resident.IsReady);
        using var prefetch = cache.Acquire([File("next")], prefetch: true); cache.Pump();
        Assert.True(prefetch.IsComplete); Assert.False(prefetch.IsReady); Assert.Equal(0, cache.PendingBytes);
        using var demand = cache.Acquire([File("next")]); Until(cache, () => demand.IsReady);
        Assert.Equal(8, cache.PinnedBytes);
    }
    [Fact]
    public void ViewCommitWaitsForAllResourcesAndFailurePreservesOldView()
    {
        using var cache = new TextureCache<Gpu>((file, _) => file.Path == "broken" ? throw new InvalidDataException() : Pixel(), (_, _) => new(1), _ => { });
        var view = new MapViewportTransition(new(0, 0, 1)); view.PresentPrepared(view.Requested);
        view.Request(new(100, 100, 1)); using var target = cache.Acquire([File("building"), File("animation")]);
        Assert.False(view.TryPresent(_ => target.IsReady)); Until(cache, () => target.IsReady);
        bool terrainReady = false;
        Assert.False(view.TryPresent(_ => terrainReady && target.IsReady));
        terrainReady = true; Assert.True(view.TryPresent(_ => terrainReady && target.IsReady)); var presented = view.Presented;
        view.Request(new(200, 200, 1)); using var failed = cache.Acquire([File("broken")]); Until(cache, () => failed.Error is not null);
        Assert.False(view.TryPresent(_ => failed.IsReady)); Assert.Equal(presented, view.Presented);
    }
    [Fact]
    public void BudgetUsesRecencyAndPhysicalByteCounts()
    {
        var released = new List<int>(); using var budget = new ResourceBudget<string, int>(8, released.Add);
        budget.Add("a", 1, 4); budget.Add("b", 2, 4); _ = budget.Get("a"); budget.Add("c", 3, 4); budget.Trim();
        Assert.Equal(new[] { 2 }, released); Assert.True(budget.Contains("a"));
        using var pin = budget.Pin("a"); budget.Add("d", 4, 8); budget.Trim(); Assert.True(budget.Contains("a")); Assert.False(budget.Contains("d"));
    }
    [Fact]
    public void BudgetTracksRemovalsAndFailedAdds()
    {
        using var budget = new ResourceBudget<int, int>(6, _ => { });
        budget.Add(1, 1, 4);
        Assert.Throws<ArgumentException>(() => budget.Add(1, 1, 4));
        Assert.Throws<OverflowException>(() => budget.Add(2, 2, long.MaxValue));
        Assert.Equal(4, budget.Bytes);
        budget.Add(2, 2, 6);
        budget.Trim();
        Assert.Equal(6, budget.Bytes);
        budget.RemoveUnused(key => key == 2);
        Assert.Equal(0, budget.Bytes);
        budget.Add(3, 3, 1);
        budget.Dispose();
        Assert.Equal(0, budget.Bytes);
    }
    [Fact]
    public void MasksUseLogicalRegionAndThresholdWithoutKeepingPixels()
    {
        var image = new PngImage(3, 1, 4, [0,0,0,0, 0,0,0,127, 0,0,0,128]);
        var region = new ImageAsset("a", File("page", 3), 1, 0, 2, 1);
        var mask = new AlphaMask(image, region, 128); Array.Clear(image.Pixels);
        Assert.False(mask.Contains(0, 0)); Assert.True(mask.Contains(1, 0)); Assert.False(mask.Contains(2, 0));
        Assert.Equal((1, 0, 1, 1), mask.Bounds);
    }
}
