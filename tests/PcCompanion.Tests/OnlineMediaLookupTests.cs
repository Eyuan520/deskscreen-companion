using System.Net;
using System.Net.Http.Headers;
using System.Text;
using PcCompanion.Core.Media;

namespace PcCompanion.Tests;

public sealed class OnlineMediaLookupTests
{
    [Fact]
    public async Task DeezerAlbumAndLrclibLyrics_AreMergedWithTheCoverDownload()
    {
        var handler = new StubHandler()
            .MapJson("api.deezer.com/search",
                """{"data":[{"album":{"title":"高清专辑","cover_xl":"https://cdn.test/cover.jpg"}}]}""")
            .MapJson("lrclib.net/api/search",
                """[{"trackName":"歌曲","artistName":"歌手","syncedLyrics":"[00:01.00]第一句\n[00:03.00]第二句","plainLyrics":"第一句"}]""")
            .MapBytes("cdn.test/cover.jpg", new byte[] { 9, 8, 7 }, "image/jpeg");
        using var lookup = new OnlineMediaLookup(new HttpClient(handler));

        var metadata = await lookup.LookupAsync("歌曲", "歌手", string.Empty);

        Assert.NotNull(metadata);
        Assert.Equal("高清专辑", metadata!.Album);
        Assert.Equal(new byte[] { 9, 8, 7 }, metadata.CoverData);
        Assert.Contains("[00:01.00]第一句", metadata.LyricText);
        Assert.DoesNotContain(handler.Requests, url => url.Contains("itunes.apple.com", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ItunesFallback_ProvidesAlbumAndUpscaledArtwork()
    {
        var handler = new StubHandler()
            .MapJson("api.deezer.com/search", """{"data":[]}""")
            .MapJson("itunes.apple.com/search",
                """{"results":[{"collectionName":"在线专辑","artworkUrl100":"https://cdn.test/art/100x100bb.jpg"}]}""")
            .MapBytes("cdn.test/art/600x600bb.jpg", new byte[] { 5, 5 }, "image/jpeg")
            .MapJson("lrclib.net/api/search", "[]");
        using var lookup = new OnlineMediaLookup(new HttpClient(handler));

        var metadata = await lookup.LookupAsync("歌曲", "歌手", string.Empty);

        Assert.NotNull(metadata);
        Assert.Equal("在线专辑", metadata!.Album);
        Assert.Equal(new byte[] { 5, 5 }, metadata.CoverData);
        Assert.Contains(handler.Requests, url => url.Contains("600x600bb", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ProviderFailures_DegradeToNullWithoutThrowing()
    {
        var handler = new StubHandler();
        using var lookup = new OnlineMediaLookup(new HttpClient(handler));

        var metadata = await lookup.LookupAsync("歌曲", "歌手", "专辑");

        Assert.Null(metadata);
    }

    [Fact]
    public async Task PositiveResults_AreCachedPerTrack()
    {
        var handler = new StubHandler()
            .MapJson("api.deezer.com/search",
                """{"data":[{"album":{"title":"缓存专辑","cover_xl":"https://cdn.test/cover.jpg"}}]}""")
            .MapJson("lrclib.net/api/search", "[]")
            .MapBytes("cdn.test/cover.jpg", new byte[] { 1 }, "image/jpeg");
        using var lookup = new OnlineMediaLookup(new HttpClient(handler));

        await lookup.LookupAsync("歌曲", "歌手", string.Empty);
        var requestCount = handler.Requests.Count;
        var second = await lookup.LookupAsync("歌曲", "歌手", string.Empty);

        Assert.NotNull(second);
        Assert.Equal("缓存专辑", second!.Album);
        Assert.Equal(requestCount, handler.Requests.Count);
    }

    [Fact]
    public async Task NeteaseProvidesChineseAlbumCoverAndLyrics()
    {
        var handler = new StubHandler()
            .MapJson("music.163.com/api/search/get/web",
                """{"result":{"songs":[{"id":1905604794,"name":"花间","duration":233018,"artists":[{"name":"徐嘉良"}]}]}}""")
            .MapJson("music.163.com/api/song/detail",
                """{"songs":[{"album":{"name":"活佛济公 电视剧原声专辑2","picUrl":"https://cdn.test/netease.jpg"}}]}""")
            .MapJson("music.163.com/api/song/lyric",
                """{"lrc":{"lyric":"[00:05.00]花间一壶酒"}}""")
            .MapBytes("cdn.test/netease.jpg", new byte[] { 4, 4, 4 }, "image/jpeg");
        using var lookup = new OnlineMediaLookup(new HttpClient(handler));

        var metadata = await lookup.LookupAsync("花间", "徐嘉良", string.Empty);

        Assert.NotNull(metadata);
        Assert.Equal("活佛济公 电视剧原声专辑2", metadata!.Album);
        Assert.Equal(new byte[] { 4, 4, 4 }, metadata.CoverData);
        Assert.Contains("[00:05.00]", metadata.LyricText);
        Assert.Equal(233.018, metadata.DurationSeconds!.Value, 0.001);
        Assert.DoesNotContain(handler.Requests, url => url.Contains("api.deezer.com", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NeteaseMismatchedSong_IsIgnoredAndOtherProvidersAreTried()
    {
        var handler = new StubHandler()
            .MapJson("music.163.com/api/search/get/web",
                """{"result":{"songs":[{"id":1,"name":"完全不同的歌","artists":[{"name":"其他歌手"}]}]}}""")
            .MapJson("api.deezer.com/search",
                """{"data":[{"album":{"title":"备用专辑","cover_xl":"https://cdn.test/cover.jpg"}}]}""")
            .MapJson("lrclib.net/api/search", "[]")
            .MapBytes("cdn.test/cover.jpg", new byte[] { 1 }, "image/jpeg");
        using var lookup = new OnlineMediaLookup(new HttpClient(handler));

        var metadata = await lookup.LookupAsync("花间", "徐嘉良", string.Empty);

        Assert.NotNull(metadata);
        Assert.Equal("备用专辑", metadata!.Album);
        Assert.DoesNotContain(handler.Requests, url => url.Contains("song/detail", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NeteaseAlbumSearch_PrefersStudioAlbumOverLiveVersion()
    {
        var handler = new StubHandler()
            .MapJson("type=10",
                """{"result":{"albums":[{"name":"新世界NEW WORLD","picUrl":"https://cdn.test/album.jpg","artists":[{"name":"华晨宇"}]}]}}""")
            .MapJson("music.163.com/api/search/get/web",
                """{"result":{"songs":[{"id":1,"name":"疯人院 (Live)","duration":290000,"artists":[{"name":"华晨宇"}],"album":{"name":"歌手·当打之年 第10期"}},{"id":2,"name":"疯人院","duration":291000,"artists":[{"name":"华晨宇"}],"album":{"name":"新世界NEW WORLD"}}]}}""")
            .MapJson("music.163.com/api/song/lyric",
                """{"lrc":{"lyric":"[00:20.00]疯人院"}}""")
            .MapBytes("cdn.test/album.jpg", new byte[] { 7, 7 }, "image/jpeg");
        using var lookup = new OnlineMediaLookup(new HttpClient(handler));

        var metadata = await lookup.LookupAsync("疯人院", "华晨宇", "新世界NEW WORLD");

        Assert.NotNull(metadata);
        Assert.Equal("新世界NEW WORLD", metadata!.Album);
        Assert.Equal(new byte[] { 7, 7 }, metadata.CoverData);
        Assert.Contains("[00:20.00]", metadata.LyricText);
        Assert.Contains(handler.Requests, url =>
            url.Contains("search/get/web", StringComparison.Ordinal) &&
            url.Contains("type=10", StringComparison.Ordinal));
        Assert.Contains(handler.Requests, url => url.Contains("/api/song/lyric?id=2", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.Requests, url => url.Contains("song/detail", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NeteaseWithoutAlbumMatch_DoesNotUseLiveVersionCover()
    {
        var handler = new StubHandler()
            .MapJson("type=10", """{"result":{"albums":[]}}""")
            .MapJson("music.163.com/api/search/get/web",
                """{"result":{"songs":[{"id":1,"name":"疯人院 (Live)","duration":290000,"artists":[{"name":"华晨宇"}],"album":{"name":"歌手·当打之年 第10期"}}]}}""")
            .MapJson("lrclib.net/api/search",
                """[{"trackName":"疯人院","artistName":"华晨宇","syncedLyrics":"[00:20.00]疯人院"}]""");
        using var lookup = new OnlineMediaLookup(new HttpClient(handler));

        var metadata = await lookup.LookupAsync("疯人院", "华晨宇", "新世界NEW WORLD");

        Assert.NotNull(metadata);
        Assert.Null(metadata!.Album);
        Assert.Null(metadata.CoverData);
        Assert.Contains("[00:20.00]", metadata.LyricText);
        Assert.DoesNotContain(handler.Requests, url => url.Contains("song/detail", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.Requests, url => url.Contains("/api/song/lyric", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeezerAlbumSearch_IsUsedBeforeTrackSearch_WhenAlbumIsKnown()
    {
        var handler = new StubHandler()
            .MapJson("api.deezer.com/search/album",
                """{"data":[{"title":"目标专辑","cover_xl":"https://cdn.test/album.jpg","artist":{"name":"歌手"}}]}""")
            .MapJson("api.deezer.com/search",
                """{"data":[{"album":{"title":"歌曲版本","cover_xl":"https://cdn.test/track.jpg"}}]}""")
            .MapJson("lrclib.net/api/search", "[]")
            .MapBytes("cdn.test/album.jpg", new byte[] { 6, 6 }, "image/jpeg");
        using var lookup = new OnlineMediaLookup(new HttpClient(handler));

        var metadata = await lookup.LookupAsync("歌曲", "歌手", "目标专辑");

        Assert.NotNull(metadata);
        Assert.Equal("目标专辑", metadata!.Album);
        Assert.Equal(new byte[] { 6, 6 }, metadata.CoverData);
        Assert.Contains(handler.Requests, url => url.Contains("api.deezer.com/search/album", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.Requests, url => url.Contains("api.deezer.com/search?q=track", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.Requests, url => url.Contains("itunes.apple.com", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NeteaseWrongAlbumVersion_DoesNotSupplyLyrics()
    {
        var handler = new StubHandler()
            .MapJson("type=10",
                """{"result":{"albums":[{"name":"魔杰座","picUrl":"https://cdn.test/album.jpg","artists":[{"name":"周杰伦"}]}]}}""")
            .MapJson("music.163.com/api/search/get/web",
                """{"result":{"songs":[{"id":3359847162,"name":"兰亭序","duration":50432,"artists":[{"name":"周杰伦."},{"name":"阿图表妹"}],"album":{"name":"孤独本是常态"}}]}}""")
            .MapJson("lrclib.net/api/search",
                """[{"trackName":"兰亭序","artistName":"周杰伦","syncedLyrics":"[00:04.37] 周杰伦 - 兰亭序\n[00:07.29] 词：方文山"}]""")
            .MapBytes("cdn.test/album.jpg", new byte[] { 3, 3 }, "image/jpeg");
        using var lookup = new OnlineMediaLookup(new HttpClient(handler));

        var metadata = await lookup.LookupAsync("兰亭序", "周杰伦", "魔杰座");

        Assert.NotNull(metadata);
        Assert.Equal(new byte[] { 3, 3 }, metadata!.CoverData);
        Assert.Contains("词：方文山", metadata.LyricText);
        Assert.DoesNotContain("阿图表妹", metadata.LyricText);
        Assert.DoesNotContain(handler.Requests, url => url.Contains("/api/song/lyric", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LrclibLyrics_RequireTrackAndArtistMatch()
    {
        var handler = new StubHandler()
            .MapJson("music.163.com/api/search/get/web", """{"result":{"songs":[]}}""")
            .MapJson("api.deezer.com/search/album", """{"data":[]}""")
            .MapJson("api.deezer.com/search", """{"data":[]}""")
            .MapJson("itunes.apple.com/search", """{"results":[]}""")
            .MapJson("lrclib.net/api/search",
                """[{"trackName":"兰亭序","artistName":"周杰伦","syncedLyrics":"[00:01.00]纯音乐，请欣赏"},{"trackName":"兰亭序","artistName":"阿图表妹","syncedLyrics":"[00:01.00]作词：阿图表妹"},{"trackName":"兰亭序","artistName":"周杰伦","syncedLyrics":"[00:04.37] 周杰伦 - 兰亭序\n[00:07.29] 词：方文山"},{"trackName":"别的歌","artistName":"周杰伦","syncedLyrics":"[00:01.00]错误歌词"}]""");
        using var lookup = new OnlineMediaLookup(new HttpClient(handler));

        var metadata = await lookup.LookupAsync("兰亭序", "周杰伦", "魔杰座");

        Assert.NotNull(metadata);
        Assert.Contains("词：方文山", metadata!.LyricText);
        Assert.DoesNotContain("纯音乐", metadata.LyricText);
        Assert.DoesNotContain("阿图表妹", metadata.LyricText);
        Assert.DoesNotContain("错误歌词", metadata.LyricText);
    }

    [Fact]
    public async Task NeteaseApiLyrics_TakePriorityOverOfficialAndLrclib()
    {
        var handler = new StubHandler()
            .MapJson("127.0.0.1:3000/search",
                """{"result":{"songs":[{"id":42,"name":"花间","artists":[{"name":"徐嘉良"}],"album":{"name":"活佛济公 电视剧原声专辑2"}}]}}""")
            .MapJson("127.0.0.1:3000/lyric", """{"lrc":{"lyric":"[00:05.00]API 歌词"}}""")
            .MapJson("music.163.com/api/search/get/web",
                """{"result":{"songs":[{"id":7,"name":"花间","artists":[{"name":"徐嘉良"}]}]}}""")
            .MapJson("music.163.com/api/song/lyric", """{"lrc":{"lyric":"[00:05.00]官方歌词"}}""")
            .MapJson("lrclib.net/api/search",
                """[{"trackName":"花间","artistName":"徐嘉良","syncedLyrics":"[00:05.00]LRCLIB 歌词"}]""");
        using var lookup = new OnlineMediaLookup(
            new HttpClient(handler),
            neteaseCloudMusicApiUrl: "http://127.0.0.1:3000");

        var metadata = await lookup.LookupAsync("花间", "徐嘉良", "活佛济公 电视剧原声专辑2");

        Assert.NotNull(metadata);
        Assert.Contains("API 歌词", metadata!.LyricText);
        Assert.DoesNotContain("官方歌词", metadata.LyricText);
        Assert.Contains(handler.Requests, url =>
            url.Contains("127.0.0.1:3000/lyric?id=42", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NeteaseApiWrongAlbum_DoesNotSupplyLyrics()
    {
        var handler = new StubHandler()
            .MapJson("127.0.0.1:3000/search",
                """{"result":{"songs":[{"id":42,"name":"兰亭序","artists":[{"name":"周杰伦"}],"album":{"name":"孤独本是常态"}}]}}""")
            .MapJson("music.163.com/api/search/get/web",
                """{"result":{"songs":[{"id":7,"name":"兰亭序","artists":[{"name":"周杰伦"}],"album":{"name":"魔杰座"}}]}}""")
            .MapJson("music.163.com/api/song/lyric", """{"lrc":{"lyric":"[00:04.37]官方歌词"}}""")
            .MapJson("lrclib.net/api/search", "[]");
        using var lookup = new OnlineMediaLookup(
            new HttpClient(handler),
            neteaseCloudMusicApiUrl: "http://127.0.0.1:3000");

        var metadata = await lookup.LookupAsync("兰亭序", "周杰伦", "魔杰座");

        Assert.NotNull(metadata);
        Assert.Contains("官方歌词", metadata!.LyricText);
        Assert.DoesNotContain(handler.Requests, url =>
            url.Contains("127.0.0.1:3000/lyric", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NeteaseApiUnavailable_FallsBackToLrclib()
    {
        var handler = new StubHandler()
            .MapJson("lrclib.net/api/search",
                """[{"trackName":"花间","artistName":"徐嘉良","syncedLyrics":"[00:05.00]LRCLIB 歌词"}]""");
        using var lookup = new OnlineMediaLookup(
            new HttpClient(handler),
            neteaseCloudMusicApiUrl: "http://127.0.0.1:3000");

        var metadata = await lookup.LookupAsync("花间", "徐嘉良", string.Empty);

        Assert.NotNull(metadata);
        Assert.Contains("LRCLIB 歌词", metadata!.LyricText);
        Assert.DoesNotContain(handler.Requests, url =>
            url.Contains("127.0.0.1:3000/lyric", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NeteaseAlbumCover_PrefersSongAlbumId()
    {
        var handler = new StubHandler()
            .MapJson("type=10",
                """{"result":{"albums":[{"id":111,"name":"门尼","picUrl":"https://cdn.test/wrong.jpg","artists":[{"name":"门尼"}]},{"id":174828916,"name":"门尼","picUrl":"https://cdn.test/right.jpg","artists":[{"name":"门尼"}]}]}}""")
            .MapJson("music.163.com/api/search/get/web",
                """{"result":{"songs":[{"id":2082326624,"name":"哀人","duration":240000,"artists":[{"name":"门尼"}],"album":{"id":174828916,"name":"门尼"}}]}}""")
            .MapJson("music.163.com/api/song/lyric", """{"lrc":{"lyric":"[00:01.00]哀人"}}""")
            .MapBytes("cdn.test/right.jpg", new byte[] { 2, 2 }, "image/jpeg")
            .MapBytes("cdn.test/wrong.jpg", new byte[] { 9, 9 }, "image/jpeg");
        using var lookup = new OnlineMediaLookup(new HttpClient(handler));

        var metadata = await lookup.LookupAsync("哀人", "门尼", "门尼");

        Assert.NotNull(metadata);
        Assert.Equal(new byte[] { 2, 2 }, metadata!.CoverData);
        Assert.DoesNotContain(handler.Requests, url =>
            url.Contains("wrong.jpg", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NeteaseAlbumCover_PrefersExactNameOverSequel()
    {
        var handler = new StubHandler()
            .MapJson("type=10",
                """{"result":{"albums":[{"id":248373043,"name":"门尼Ⅱ：剧场","picUrl":"https://cdn.test/wrong.jpg","artists":[{"name":"门尼"}]},{"id":174828916,"name":"门尼","picUrl":"https://cdn.test/right.jpg","artists":[{"name":"门尼"}]}]}}""")
            .MapJson("music.163.com/api/search/get/web",
                """{"result":{"songs":[{"id":2082326624,"name":"哀人","duration":240000,"artists":[{"name":"门尼"}],"album":{"name":"门尼"}}]}}""")
            .MapJson("music.163.com/api/song/lyric", """{"lrc":{"lyric":"[00:01.00]哀人"}}""")
            .MapBytes("cdn.test/right.jpg", new byte[] { 2, 2 }, "image/jpeg")
            .MapBytes("cdn.test/wrong.jpg", new byte[] { 9, 9 }, "image/jpeg");
        using var lookup = new OnlineMediaLookup(new HttpClient(handler));

        var metadata = await lookup.LookupAsync("哀人", "门尼", "门尼");

        Assert.NotNull(metadata);
        Assert.Equal(new byte[] { 2, 2 }, metadata!.CoverData);
        Assert.DoesNotContain(handler.Requests, url =>
            url.Contains("wrong.jpg", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NeteaseApiConnectionFailure_DoesNotWriteDiagnostics()
    {
        var diagnostics = new List<string>();
        using var lookup = new OnlineMediaLookup(
            new HttpClient(new ConnectionRefusedHandler()),
            diagnostic: (code, message) => diagnostics.Add($"{code}: {message}"),
            neteaseCloudMusicApiUrl: "http://127.0.0.1:3000");

        var metadata = await lookup.LookupAsync("歌曲", "歌手", "专辑");

        Assert.Null(metadata);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task QqMusicLyrics_TakePriorityOverAllOtherSources()
    {
        var handler = new StubHandler()
            .MapJson("client_search_cp",
                """{"code":0,"data":{"song":{"list":[{"songmid":"003abc","songname":"花间","albumname":"活佛济公 电视剧原声专辑2","singer":[{"name":"徐嘉良"}]}]}}}""")
            .MapJson("fcg_query_lyric_new.fcg",
                "MusicJsonCallback({\"retcode\":0,\"code\":0,\"lyric\":\"[00:03.00]QQ &#26085; &#10;[00:06.00]QQ 歌词\"})")
            .MapJson("127.0.0.1:3000/search",
                """{"result":{"songs":[{"id":42,"name":"花间","artists":[{"name":"徐嘉良"}],"album":{"name":"活佛济公 电视剧原声专辑2"}}]}}""")
            .MapJson("127.0.0.1:3000/lyric", """{"lrc":{"lyric":"[00:05.00]API 歌词"}}""")
            .MapJson("music.163.com/api/search/get/web",
                """{"result":{"songs":[{"id":7,"name":"花间","artists":[{"name":"徐嘉良"}]}]}}""")
            .MapJson("music.163.com/api/song/lyric", """{"lrc":{"lyric":"[00:05.00]官方歌词"}}""")
            .MapJson("lrclib.net/api/search",
                """[{"trackName":"花间","artistName":"徐嘉良","syncedLyrics":"[00:05.00]LRCLIB 歌词"}]""");
        using var lookup = new OnlineMediaLookup(
            new HttpClient(handler),
            neteaseCloudMusicApiUrl: "http://127.0.0.1:3000");

        var metadata = await lookup.LookupAsync("花间", "徐嘉良", "活佛济公 电视剧原声专辑2");

        Assert.NotNull(metadata);
        Assert.Contains("QQ 歌词", metadata!.LyricText);
        Assert.DoesNotContain("API 歌词", metadata.LyricText);
        Assert.Contains(handler.Requests, url =>
            url.Contains("songmid=003abc", StringComparison.Ordinal));
    }

    [Fact]
    public async Task QqMusicWrongAlbum_FallsBackToNeteaseApi()
    {
        var handler = new StubHandler()
            .MapJson("client_search_cp",
                """{"code":0,"data":{"song":{"list":[{"songmid":"003live","songname":"兰亭序","albumname":"演唱会现场","singer":[{"name":"周杰伦"}]}]}}}""")
            .MapJson("127.0.0.1:3000/search",
                """{"result":{"songs":[{"id":42,"name":"兰亭序","artists":[{"name":"周杰伦"}],"album":{"name":"魔杰座"}}]}}""")
            .MapJson("127.0.0.1:3000/lyric", """{"lrc":{"lyric":"[00:05.00]API 歌词"}}""")
            .MapJson("music.163.com/api/search/get/web",
                """{"result":{"songs":[{"id":7,"name":"兰亭序","artists":[{"name":"周杰伦"}]}]}}""")
            .MapJson("lrclib.net/api/search", "[]");
        using var lookup = new OnlineMediaLookup(
            new HttpClient(handler),
            neteaseCloudMusicApiUrl: "http://127.0.0.1:3000");

        var metadata = await lookup.LookupAsync("兰亭序", "周杰伦", "魔杰座");

        Assert.NotNull(metadata);
        Assert.Contains("API 歌词", metadata!.LyricText);
        Assert.DoesNotContain(handler.Requests, url =>
            url.Contains("fcg_query_lyric_new.fcg", StringComparison.Ordinal));
    }

    [Fact]
    public async Task QqMusicLyrics_ParsePlainJsonResponse()
    {
        var handler = new StubHandler()
            .MapJson("client_search_cp",
                """{"code":0,"data":{"song":{"list":[{"songmid":"00128N3r2SYKMF","songname":"兰亭序","albumname":"魔杰座","singer":[{"name":"周杰伦"}]}]}}}""")
            .MapJson("fcg_query_lyric_new.fcg",
                """{"retcode":0,"code":0,"lyric":"[ti:兰亭序]\n[00:06.51]词：方文山\n[00:26.07]兰亭临帖 行书如行云流水"}""")
            .MapJson("lrclib.net/api/search", "[]");
        using var lookup = new OnlineMediaLookup(new HttpClient(handler));

        var metadata = await lookup.LookupAsync("兰亭序", "周杰伦", "魔杰座");

        Assert.NotNull(metadata);
        Assert.Contains("兰亭临帖", metadata!.LyricText);
    }

    private sealed class ConnectionRefusedHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var url = request.RequestUri?.ToString() ?? string.Empty;
            if (url.Contains("127.0.0.1:3000", StringComparison.Ordinal))
            {
                throw new HttpRequestException("由于目标计算机积极拒绝，无法连接。");
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _requests = new();

        public IReadOnlyList<string> Requests => _requests;

        public StubHandler MapJson(string urlFragment, string body)
        {
            _routes[urlFragment] = () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            return this;
        }

        public StubHandler MapBytes(string urlFragment, byte[] body, string contentType)
        {
            _routes[urlFragment] = () =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(body)
                };
                response.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
                return response;
            };
            return this;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var url = request.RequestUri?.ToString() ?? string.Empty;
            _requests.Add(url);
            foreach (var (fragment, factory) in _routes)
            {
                if (url.Contains(fragment, StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(factory());
                }
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
