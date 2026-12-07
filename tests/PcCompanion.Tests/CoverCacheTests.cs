using System.Drawing;
using PcCompanion.Core.Media;

namespace PcCompanion.Tests;

public sealed class CoverCacheTests
{
    [Fact]
    public void Transcoder_PreservesAvailableResolutionUpTo1024Pixels_AndEncodesJpegWithin512KiB()
    {
        var source = MediaTestData.CreatePng(1200, 600, seed: 7);

        var jpeg = CoverTranscoder.TranscodeWithDimensions(source);

        Assert.NotNull(jpeg);
        Assert.True(jpeg!.Data.Length <= CoverTranscoder.MaxBytes);
        Assert.Equal(1024, jpeg.Width);
        Assert.Equal(512, jpeg.Height);
        using var image = Image.FromStream(new MemoryStream(jpeg.Data));
        Assert.Equal(jpeg.Width, image.Width);
        Assert.Equal(jpeg.Height, image.Height);
        Assert.Equal(System.Drawing.Imaging.ImageFormat.Jpeg.Guid, image.RawFormat.Guid);
    }

    [Fact]
    public void Transcoder_DoesNotUpscaleSmallImages()
    {
        var source = MediaTestData.CreatePng(300, 200, seed: 9);

        var jpeg = CoverTranscoder.TranscodeWithDimensions(source);

        Assert.NotNull(jpeg);
        Assert.Equal(300, jpeg!.Width);
        Assert.Equal(200, jpeg.Height);
    }

    [Fact]
    public async Task Cache_UsesSha256CoverId_AndReusesDiskEntry()
    {
        var directory = CreateDirectory();
        try
        {
            using var cache = new CoverCache(directory);
            var source = MediaTestData.CreatePng(500, 400, seed: 11);

            var first = await cache.GetOrAddAsync(source);
            var second = await cache.GetOrAddAsync(source);
            var fromDisk = await cache.GetAsync(first!.CoverId);

            Assert.NotNull(first);
            Assert.NotNull(second);
            Assert.NotNull(fromDisk);
            Assert.Equal(64, first.CoverId.Length);
            Assert.True(CoverCache.IsValidCoverId(first.CoverId));
            Assert.Equal(CoverCache.ComputeCoverId(first.Data), first.CoverId);
            Assert.Equal(first.CoverId, second.CoverId);
            Assert.Equal(first.Data, fromDisk.Data);
            Assert.Equal(first.Width, fromDisk.Width);
            Assert.Equal(first.Height, fromDisk.Height);
            Assert.InRange(first.Width, 1, CoverTranscoder.MaxDimension);
            Assert.InRange(first.Height, 1, CoverTranscoder.MaxDimension);
            Assert.Single(Directory.GetFiles(directory, "*.jpg"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Cache_Cleanup_KeepsEntryCountBounded()
    {
        var directory = CreateDirectory();
        try
        {
            using var cache = new CoverCache(directory, maxEntries: 2);
            for (var seed = 1; seed <= 4; seed++)
            {
                var cover = await cache.GetOrAddAsync(MediaTestData.CreatePng(300, 200, seed));
                Assert.NotNull(cover);
            }

            Assert.True(Directory.GetFiles(directory, "*.jpg").Length <= 2);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Cache_Cleanup_KeepsByteBudgetBounded()
    {
        var directory = CreateDirectory();
        try
        {
            using var cache = new CoverCache(directory, maxBytes: CoverTranscoder.MaxBytes);
            for (var seed = 1; seed <= 3; seed++)
            {
                var cover = await cache.GetOrAddAsync(MediaTestData.CreatePng(600, 400, seed));
                Assert.NotNull(cover);
                var files = Directory.GetFiles(directory, "*.jpg");
                Assert.True(files.Sum(file => new FileInfo(file).Length) <= CoverTranscoder.MaxBytes);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task InvalidCover_IsIgnoredWithoutCreatingCacheFiles()
    {
        var directory = CreateDirectory();
        try
        {
            using var cache = new CoverCache(directory);

            var cover = await cache.GetOrAddAsync(new byte[] { 1, 2, 3, 4 });

            Assert.Null(cover);
            Assert.Empty(Directory.GetFiles(directory, "*.jpg"));
            Assert.Null(await cache.GetAsync("../outside"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PcCompanion.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
