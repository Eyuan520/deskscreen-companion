using System.Net;
using System.Text;
using PcCompanion.Core.Media;

namespace PcCompanion.Tests;

public sealed class MediaResourceServerTests
{
    [Fact]
    public async Task ServesCoverAndLyrics_AndReturnsNotFoundForUnknownResources()
    {
        var store = new MediaResourceStore();
        var coverBytes = new byte[] { 1, 2, 3, 4 };
        var coverId = store.Put(MediaResourceKind.Cover, coverBytes, "image/jpeg");
        var lyricText = "[00:01.00]第一行\r\n[00:03.50]第二行\r\n";
        var lyricId = store.Put(MediaResourceKind.Lyrics, Encoding.UTF8.GetBytes(lyricText), "text/plain; charset=utf-8");

        await using var server = new MediaResourceServer(store, 0);
        await server.StartAsync();
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

        Assert.Equal(coverBytes, await client.GetByteArrayAsync(server.CoverUrl(coverId)));
        Assert.Equal(lyricText, await client.GetStringAsync(server.LyricsUrl(lyricId)));

        var missingCover = await client.GetAsync($"{server.BaseUrl}/media/cover/{new string('a', 64)}");
        var missingLyrics = await client.GetAsync($"{server.BaseUrl}/media/lyrics/{new string('b', 64)}.lrc");
        var unknownRoute = await client.GetAsync($"{server.BaseUrl}/health");

        Assert.Equal(HttpStatusCode.NotFound, missingCover.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missingLyrics.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknownRoute.StatusCode);
    }

    [Fact]
    public async Task LyricsUrl_IsAlsoServedWithoutTheLrcExtension()
    {
        var store = new MediaResourceStore();
        var lyricId = store.Put(MediaResourceKind.Lyrics, Encoding.UTF8.GetBytes("[00:00.00]hi"), "text/plain; charset=utf-8");
        await using var server = new MediaResourceServer(store, 0);
        await server.StartAsync();
        using var client = new HttpClient();

        var text = await client.GetStringAsync($"{server.BaseUrl}/media/lyrics/{lyricId}");

        Assert.Equal("[00:00.00]hi", text);
    }

    [Fact]
    public void Store_UsesContentHashIdsAndRejectsInvalidResources()
    {
        var store = new MediaResourceStore();
        var id = store.Put(MediaResourceKind.Cover, new byte[] { 7, 7, 7 }, "image/jpeg");

        Assert.Equal(64, id.Length);
        Assert.True(MediaResourceStore.IsValidId(id));
        Assert.Same(store.Get(MediaResourceKind.Cover, id), store.Get(MediaResourceKind.Cover, id));
        Assert.Null(store.Get(MediaResourceKind.Lyrics, id));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => store.Put(MediaResourceKind.Lyrics, Array.Empty<byte>(), "text/plain"));
    }
}
