using System.Net;
using System.Text;
using System.Text.Json;

namespace PcCompanion.Core.Media;

public sealed record OnlineMediaMetadata(
    string? Album,
    byte[]? CoverData,
    string? LyricText,
    double? DurationSeconds = null);

public interface IOnlineMediaLookup
{
    Task<OnlineMediaMetadata?> LookupAsync(
        string title,
        string artist,
        string album,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Resolves missing album metadata, high-resolution cover art and synchronized LRC lyrics
/// from public music catalogs. All failures degrade to null so local/SMTC data remains usable.
/// </summary>
public sealed class OnlineMediaLookup : IOnlineMediaLookup, IDisposable
{
    private const int MaxCoverBytes = 6 * 1024 * 1024;
    private const int MaxLyricsBytes = 512 * 1024;
    private const int MaxCacheEntries = 32;
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan QqBudget = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan NeteaseApiBudget = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan NeteaseBudget = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan CatalogBudget = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan LyricsBudget = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan CoverBudget = TimeSpan.FromSeconds(6);

    private static readonly HttpClient SharedClient = CreateClient();

    private readonly HttpClient _http;
    private readonly TimeProvider _timeProvider;
    private readonly Action<string, string>? _diagnostic;
    private readonly string? _neteaseApiBaseUrl;
    private readonly object _gate = new();
    private readonly Dictionary<string, CacheEntry> _cache = new(StringComparer.Ordinal);

    public OnlineMediaLookup(
        HttpClient? httpClient = null,
        TimeProvider? timeProvider = null,
        Action<string, string>? diagnostic = null,
        string? neteaseCloudMusicApiUrl = null)
    {
        _http = httpClient ?? SharedClient;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _diagnostic = diagnostic;
        _neteaseApiBaseUrl = string.IsNullOrWhiteSpace(neteaseCloudMusicApiUrl)
            ? null
            : neteaseCloudMusicApiUrl.Trim().TrimEnd('/');
    }

    public async Task<OnlineMediaMetadata?> LookupAsync(
        string title,
        string artist,
        string album,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var key = BuildKey(title, artist, album);
        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var cached) && cached.ExpiresAt > _timeProvider.GetUtcNow())
            {
                return cached.Value;
            }
        }

        OnlineMediaMetadata? result;
        try
        {
            // 歌词四层并行取回、按优先级采用：
            // QQ 音乐官方 → 自建 NeteaseCloudMusicApi → 网易云官方 → LRCLIB。
            // 并行可避免高优先级信源超时后整体串行等待；Deezer 等目录服务也不能占用歌词预算。
            var qqLyricsTask = SafeAsync(
                token => LookupQqLyricsAsync(title, artist, album, token),
                QqBudget,
                cancellationToken);
            var apiLyricsTask = SafeAsync(
                token => LookupNeteaseApiLyricsAsync(title, artist, album, token),
                NeteaseApiBudget,
                cancellationToken,
                quiet: true);
            var neteaseTask = SafeAsync(
                token => LookupNeteaseAsync(title, artist, album, token),
                NeteaseBudget,
                cancellationToken);
            var lyricsTask = SafeAsync(
                token => LookupLyricsAsync(title, artist, token),
                LyricsBudget,
                cancellationToken);
            await Task.WhenAll(qqLyricsTask, apiLyricsTask, neteaseTask, lyricsTask).ConfigureAwait(false);

            var netease = await neteaseTask.ConfigureAwait(false);
            var catalog = netease is not null
                ? new CatalogMatch(netease.Album, netease.CoverUrl)
                : await SafeAsync(
                    token => LookupCatalogAsync(title, artist, album, token),
                    CatalogBudget,
                    cancellationToken).ConfigureAwait(false);
            var lyricText = await qqLyricsTask.ConfigureAwait(false);
            lyricText ??= await apiLyricsTask.ConfigureAwait(false);
            lyricText ??= netease?.Lyrics;
            lyricText ??= await lyricsTask.ConfigureAwait(false);

            byte[]? coverData = null;
            if (!string.IsNullOrWhiteSpace(catalog?.CoverUrl))
            {
                coverData = await SafeAsync(
                    token => DownloadBytesAsync(catalog!.CoverUrl!, MaxCoverBytes, token),
                    CoverBudget,
                    cancellationToken).ConfigureAwait(false);
            }

            result = new OnlineMediaMetadata(
                Normalize(catalog?.Album),
                coverData,
                Normalize(lyricText),
                netease?.DurationSeconds ?? catalog?.DurationSeconds);
            if (result.Album is null &&
                result.CoverData is null &&
                result.LyricText is null &&
                result.DurationSeconds is null)
            {
                result = null;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Report("ONLINE_LOOKUP_FAILED", ex.Message);
            result = null;
        }

        if (result is not null)
        {
            lock (_gate)
            {
                TrimCache();
                _cache[key] = new CacheEntry(result, _timeProvider.GetUtcNow() + CacheLifetime);
            }
        }

        return result;
    }

    public void Dispose()
    {
    }

    /// <summary>
    /// 通过自建的 NeteaseCloudMusicApi 服务取歌词。该服务转发并补签官方接口，
    /// 能覆盖官方接口被限制或返回不完整的场景；服务未启动时快速失败，交给后续图层。
    /// </summary>
    private async Task<string?> LookupNeteaseApiLyricsAsync(
        string title,
        string artist,
        string album,
        CancellationToken cancellationToken)
    {
        if (_neteaseApiBaseUrl is null || string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var term = string.IsNullOrWhiteSpace(artist) ? title : $"{title} {artist}";
        var searchUrl = $"{_neteaseApiBaseUrl}/search" +
            $"?keywords={Uri.EscapeDataString(term)}&type=1&limit=10&offset=0";
        using var searchResponse = await _http.GetAsync(
            searchUrl,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        if (!searchResponse.IsSuccessStatusCode)
        {
            return null;
        }

        using var searchDocument = await ParseJsonAsync(searchResponse, cancellationToken).ConfigureAwait(false);
        if (!searchDocument.RootElement.TryGetProperty("result", out var result) ||
            result.ValueKind != JsonValueKind.Object ||
            !result.TryGetProperty("songs", out var songs) ||
            songs.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var matched = SelectSong(songs, title, artist, album, out _, out var albumMatched);
        if (matched is not { } song || !albumMatched)
        {
            // 专辑不一致时可能是 Live/翻唱/剪辑版本，交给后续图层。
            return null;
        }

        var songId = ReadLong(song, "id");
        if (songId is null)
        {
            return null;
        }

        var lyricUrl = $"{_neteaseApiBaseUrl}/lyric?id={songId.Value}&lv=-1&kv=-1&tv=-1";
        using var lyricResponse = await _http.GetAsync(
            lyricUrl,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        if (!lyricResponse.IsSuccessStatusCode)
        {
            return null;
        }

        using var lyricDocument = await ParseJsonAsync(lyricResponse, cancellationToken).ConfigureAwait(false);
        if (!lyricDocument.RootElement.TryGetProperty("lrc", out var lrc) ||
            lrc.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var lyrics = Normalize(ReadString(lrc, "lyric"));
        return IsInstrumentalPlaceholder(lyrics) ? null : lyrics;
    }

    /// <summary>
    /// 通过 QQ 音乐官方接口取歌词：先按歌名 + 歌手搜索，再用专辑校验版本，
    /// 最后按 songmid 拉取 LRC。接口需要 y.qq.com 来源页，失败时交给后续图层。
    /// </summary>
    private async Task<string?> LookupQqLyricsAsync(
        string title,
        string artist,
        string album,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var term = string.IsNullOrWhiteSpace(artist) ? title : $"{title} {artist}";
        var searchUrl = "https://c.y.qq.com/soso/fcgi-bin/client_search_cp" +
            $"?format=json&n=10&p=1&cr=1&g_tk=5381&w={Uri.EscapeDataString(term)}";
        using var searchResponse = await GetQqAsync(searchUrl, cancellationToken).ConfigureAwait(false);
        if (!searchResponse.IsSuccessStatusCode)
        {
            return null;
        }

        var searchBody = await ReadStringAsync(searchResponse, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(searchBody))
        {
            return null;
        }

        // 无结果时 QQ 可能返回纯文本而不是 JSON，直接放弃该层，避免无谓告警。
        var searchJson = StripJsonp(searchBody);
        if (!searchJson.StartsWith('{'))
        {
            return null;
        }

        using var searchDocument = JsonDocument.Parse(searchJson);
        if (!searchDocument.RootElement.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("song", out var songNode) ||
            songNode.ValueKind != JsonValueKind.Object ||
            !songNode.TryGetProperty("list", out var list) ||
            list.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        string? songMid = null;
        var bestScore = 0;
        foreach (var candidate in list.EnumerateArray())
        {
            if (!Matches(title, ReadString(candidate, "songname")))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(artist) && !QqArtistMatches(artist, candidate))
            {
                continue;
            }

            // 与其它歌词源一致：专辑不一致的 Live/翻唱版本不采信。
            var score = string.IsNullOrWhiteSpace(album)
                ? 1
                : AlbumMatchScore(album, ReadString(candidate, "albumname"));
            if (score == 0)
            {
                continue;
            }

            var mid = ReadString(candidate, "songmid");
            if (string.IsNullOrWhiteSpace(mid))
            {
                continue;
            }

            if (score > bestScore)
            {
                bestScore = score;
                songMid = mid;
                if (score == 2)
                {
                    break;
                }
            }
        }

        if (songMid is null)
        {
            return null;
        }

        var lyricUrl = "https://c.y.qq.com/lyric/fcgi-bin/fcg_query_lyric_new.fcg" +
            $"?songmid={Uri.EscapeDataString(songMid)}&format=json&nobase64=1&g_tk=5381";
        using var lyricResponse = await GetQqAsync(lyricUrl, cancellationToken).ConfigureAwait(false);
        if (!lyricResponse.IsSuccessStatusCode)
        {
            return null;
        }

        var lyricBody = await ReadStringAsync(lyricResponse, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(lyricBody))
        {
            return null;
        }

        // 无歌词时返回 "Lyric not found" 之类的纯文本，按无结果处理。
        var lyricJson = StripJsonp(lyricBody);
        if (!lyricJson.StartsWith('{'))
        {
            return null;
        }

        using var lyricDocument = JsonDocument.Parse(lyricJson);
        var lyrics = Normalize(DecodeQqLyric(ReadString(lyricDocument.RootElement, "lyric")));
        if (string.IsNullOrWhiteSpace(lyrics) || IsInstrumentalPlaceholder(lyrics))
        {
            return null;
        }

        return lyrics;
    }

    private async Task<HttpResponseMessage> GetQqAsync(string url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36");
        request.Headers.TryAddWithoutValidation("Referer", "https://y.qq.com/");
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<string?> ReadStringAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>QQ 接口可能返回 JSONP，也可能直接返回 JSON；只有回调外壳在前时才剥离。</summary>
    private static string StripJsonp(string body)
    {
        var trimmed = body.Trim();
        var firstParen = trimmed.IndexOf('(');
        var firstBrace = trimmed.IndexOf('{');
        if (firstParen >= 0 &&
            (firstBrace < 0 || firstParen < firstBrace) &&
            trimmed.EndsWith(")", StringComparison.Ordinal))
        {
            return trimmed[(firstParen + 1)..^1];
        }

        return trimmed;
    }

    /// <summary>歌词可能带 HTML 实体或 base64 编码，统一还原为纯文本 LRC。</summary>
    private static string? DecodeQqLyric(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var decoded = WebUtility.HtmlDecode(raw).Replace("\\n", "\n", StringComparison.Ordinal);
        if (decoded.Contains('[', StringComparison.Ordinal))
        {
            return decoded;
        }

        // 未识别到时间标签时，尝试按 base64 还原一次。
        try
        {
            var bytes = Convert.FromBase64String(decoded.Trim());
            var text = Encoding.UTF8.GetString(bytes);
            return text.Contains('[', StringComparison.Ordinal) ? text : decoded;
        }
        catch (FormatException)
        {
            return decoded;
        }
    }

    private static bool QqArtistMatches(string artist, JsonElement candidate)
    {
        if (!candidate.TryGetProperty("singer", out var singers) ||
            singers.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var singer in singers.EnumerateArray())
        {
            if (Matches(artist, ReadString(singer, "name")))
            {
                return true;
            }
        }

        return false;
    }

    private async Task<NeteaseMatch?> LookupNeteaseAsync(
        string title,
        string artist,
        string album,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var term = string.IsNullOrWhiteSpace(artist) ? title : $"{title} {artist}";
        var searchUrl = "https://music.163.com/api/search/get/web" +
            $"?s={Uri.EscapeDataString(term)}&type=1&limit=5&offset=0";
        using var searchResponse = await GetNeteaseAsync(searchUrl, cancellationToken).ConfigureAwait(false);
        if (!searchResponse.IsSuccessStatusCode)
        {
            return null;
        }

        using var searchDocument = await ParseJsonAsync(searchResponse, cancellationToken).ConfigureAwait(false);
        if (!searchDocument.RootElement.TryGetProperty("result", out var resultElement) ||
            resultElement.ValueKind != JsonValueKind.Object ||
            !resultElement.TryGetProperty("songs", out var songs) ||
            songs.ValueKind != JsonValueKind.Array ||
            songs.GetArrayLength() == 0)
        {
            return null;
        }

        var matchedSong = SelectSong(songs, title, artist, album, out var matchedAlbumName, out var albumMatched);
        if (matchedSong is not { } song)
        {
            return null;
        }

        var songId = ReadLong(song, "id");
        if (songId is null)
        {
            return null;
        }

        var durationMs = ReadLong(song, "duration");
        var durationSeconds = durationMs is > 0 ? durationMs.Value / 1000.0 : (double?)null;

        string? resolvedAlbum = albumMatched ? matchedAlbumName : null;
        string? cover = null;
        if (!string.IsNullOrWhiteSpace(album))
        {
            // 优先按歌曲所属专辑 ID 精确取图，再回退专辑名检索；
            // 避免“门尼”与“门尼Ⅱ：剧场”这类同名续作互相串图。
            var songAlbumId = ReadNestedLong(song, "album", "id");
            cover = await LookupNeteaseAlbumCoverAsync(album, artist, songAlbumId, cancellationToken)
                .ConfigureAwait(false);
            if (cover is null && albumMatched)
            {
                var detail = await LookupNeteaseSongDetailAsync(songId.Value, cancellationToken).ConfigureAwait(false);
                cover = detail.CoverUrl;
                resolvedAlbum ??= detail.Album;
            }
        }
        else
        {
            var detail = await LookupNeteaseSongDetailAsync(songId.Value, cancellationToken).ConfigureAwait(false);
            cover = detail.CoverUrl;
            resolvedAlbum = detail.Album ?? resolvedAlbum;
        }

        // 歌名和歌手命中但专辑不一致时，很可能是 Live/翻唱/合集版本；
        // 此时不再采信该版本的歌词与时长，交给 LRCLIB 的严格匹配结果。
        var trustSongMatch = string.IsNullOrWhiteSpace(album) || albumMatched;
        if (!trustSongMatch)
        {
            durationSeconds = null;
        }

        string? lyrics = null;
        if (trustSongMatch)
        {
            var lyricUrl = $"https://music.163.com/api/song/lyric?id={songId.Value}&lv=-1&kv=-1&tv=-1";
            using var lyricResponse = await GetNeteaseAsync(lyricUrl, cancellationToken).ConfigureAwait(false);
            if (lyricResponse.IsSuccessStatusCode)
            {
                using var lyricDocument = await ParseJsonAsync(lyricResponse, cancellationToken).ConfigureAwait(false);
                if (lyricDocument.RootElement.TryGetProperty("lrc", out var lrc) &&
                    lrc.ValueKind == JsonValueKind.Object)
                {
                    lyrics = ReadString(lrc, "lyric");
                }
            }

            if (IsInstrumentalPlaceholder(lyrics))
            {
                lyrics = null;
            }
        }

        if (resolvedAlbum is null &&
            cover is null &&
            string.IsNullOrWhiteSpace(lyrics) &&
            durationSeconds is null)
        {
            return null;
        }

        return new NeteaseMatch(resolvedAlbum, cover, lyrics, durationSeconds);
    }

    private async Task<string?> LookupNeteaseAlbumCoverAsync(
        string album,
        string artist,
        long? preferredAlbumId,
        CancellationToken cancellationToken)
    {
        var term = string.IsNullOrWhiteSpace(artist) ? album : $"{album} {artist}";
        var url = "https://music.163.com/api/search/get/web" +
            $"?s={Uri.EscapeDataString(term)}&type=10&limit=10&offset=0";
        using var response = await GetNeteaseAsync(url, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        using var document = await ParseJsonAsync(response, cancellationToken).ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("result", out var result) ||
            result.ValueKind != JsonValueKind.Object ||
            !result.TryGetProperty("albums", out var albums) ||
            albums.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        // 先按歌曲所属专辑 ID 精确取图：同名专辑、续作专辑都以此为准。
        if (preferredAlbumId is { } preferredId)
        {
            foreach (var candidate in albums.EnumerateArray())
            {
                if (ReadLong(candidate, "id") == preferredId &&
                    BuildAlbumCoverUrl(candidate) is { } exactCover)
                {
                    return exactCover;
                }
            }
        }

        JsonElement? bestCandidate = null;
        var bestScore = 0;
        foreach (var candidate in albums.EnumerateArray())
        {
            var score = AlbumMatchScore(album, ReadString(candidate, "name"));
            if (score == 0)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(artist) && !Matches(artist, ReadArtistName(candidate)))
            {
                continue;
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestCandidate = candidate;
                if (score == 2)
                {
                    break;
                }
            }
        }

        return bestCandidate is { } best ? BuildAlbumCoverUrl(best) : null;
    }

    private static string? BuildAlbumCoverUrl(JsonElement album)
    {
        var picture = ReadString(album, "picUrl");
        return string.IsNullOrWhiteSpace(picture) ? null : AppendImageSize(picture, "800y800");
    }

    private async Task<(string? Album, string? CoverUrl)> LookupNeteaseSongDetailAsync(
        long songId,
        CancellationToken cancellationToken)
    {
        var detailUrl = $"https://music.163.com/api/song/detail?ids=%5B{songId}%5D";
        using var detailResponse = await GetNeteaseAsync(detailUrl, cancellationToken).ConfigureAwait(false);
        if (!detailResponse.IsSuccessStatusCode)
        {
            return (null, null);
        }

        using var detailDocument = await ParseJsonAsync(detailResponse, cancellationToken).ConfigureAwait(false);
        if (!detailDocument.RootElement.TryGetProperty("songs", out var detailSongs) ||
            detailSongs.ValueKind != JsonValueKind.Array ||
            detailSongs.GetArrayLength() == 0 ||
            !detailSongs[0].TryGetProperty("album", out var albumElement) ||
            albumElement.ValueKind != JsonValueKind.Object)
        {
            return (null, null);
        }

        var album = ReadString(albumElement, "name");
        var picture = ReadString(albumElement, "picUrl");
        return (album, string.IsNullOrWhiteSpace(picture) ? null : AppendImageSize(picture, "800y800"));
    }

    private async Task<HttpResponseMessage> GetNeteaseAsync(string url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36");
        request.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
        return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<JsonDocument> ParseJsonAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private async Task<CatalogMatch?> LookupCatalogAsync(
        string title,
        string artist,
        string album,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(album))
        {
            // 专辑已知时只查专辑，不再用歌名命中单曲版本。
            var deezerAlbum = await SafeAsync(
                token => LookupDeezerAlbumAsync(album, artist, token),
                TimeSpan.FromSeconds(3),
                cancellationToken).ConfigureAwait(false);
            if (deezerAlbum is { CoverUrl: not null })
            {
                return deezerAlbum;
            }

            var itunesAlbum = await SafeAsync(
                token => LookupItunesAlbumAsync(album, artist, token),
                TimeSpan.FromSeconds(3),
                cancellationToken).ConfigureAwait(false);
            return itunesAlbum ?? deezerAlbum;
        }

        // Deezer is unreachable in some regions and can stall for seconds; cap it so the
        // iTunes fallback still gets a chance inside the catalog budget.
        var deezer = await SafeAsync(
            token => LookupDeezerAsync(title, artist, token),
            TimeSpan.FromSeconds(3),
            cancellationToken).ConfigureAwait(false);
        if (deezer is { Album: not null, CoverUrl: not null })
        {
            return deezer;
        }

        var itunes = await SafeAsync(
            token => LookupItunesAsync(title, artist, token),
            TimeSpan.FromSeconds(3),
            cancellationToken).ConfigureAwait(false);
        return new CatalogMatch(
            Normalize(deezer?.Album) ?? Normalize(itunes?.Album),
            Normalize(deezer?.CoverUrl) ?? Normalize(itunes?.CoverUrl),
            deezer?.DurationSeconds ?? itunes?.DurationSeconds);
    }

    private async Task<CatalogMatch?> LookupDeezerAlbumAsync(
        string album,
        string artist,
        CancellationToken cancellationToken)
    {
        var query = string.IsNullOrWhiteSpace(artist)
            ? $"album:\"{album}\""
            : $"album:\"{album}\" artist:\"{artist}\"";
        var url = $"https://api.deezer.com/search/album?q={Uri.EscapeDataString(query)}&limit=5";
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        CatalogMatch? bestMatch = null;
        var bestScore = 0;
        foreach (var item in data.EnumerateArray())
        {
            var title = ReadString(item, "title");
            var score = AlbumMatchScore(album, title);
            if (score == 0)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(artist) &&
                !Matches(artist, ReadNestedString(item, "artist", "name")))
            {
                continue;
            }

            if (score > bestScore)
            {
                bestScore = score;
                var cover = ReadString(item, "cover_xl") ?? ReadString(item, "cover_big");
                bestMatch = new CatalogMatch(title, cover);
                if (score == 2)
                {
                    break;
                }
            }
        }

        return bestMatch;
    }

    private async Task<CatalogMatch?> LookupItunesAlbumAsync(
        string album,
        string artist,
        CancellationToken cancellationToken)
    {
        var term = string.IsNullOrWhiteSpace(artist) ? album : $"{album} {artist}";
        var url = "https://itunes.apple.com/search" +
            $"?term={Uri.EscapeDataString(term)}&media=music&entity=album&limit=5&country=CN";
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("results", out var results) ||
            results.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        CatalogMatch? bestMatch = null;
        var bestScore = 0;
        foreach (var item in results.EnumerateArray())
        {
            var collectionName = ReadString(item, "collectionName");
            var score = AlbumMatchScore(album, collectionName);
            if (score == 0)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(artist) && !Matches(artist, ReadString(item, "artistName")))
            {
                continue;
            }

            if (score > bestScore)
            {
                bestScore = score;
                var artwork = ReadString(item, "artworkUrl100");
                bestMatch = new CatalogMatch(
                    collectionName,
                    artwork is null ? null : UpscaleItunesArtwork(artwork));
                if (score == 2)
                {
                    break;
                }
            }
        }

        return bestMatch;
    }

    private async Task<CatalogMatch?> LookupDeezerAsync(string title, string artist, CancellationToken cancellationToken)
    {
        var query = string.IsNullOrWhiteSpace(artist)
            ? $"track:\"{title}\""
            : $"track:\"{title}\" artist:\"{artist}\"";
        var url = $"https://api.deezer.com/search?q={Uri.EscapeDataString(query)}&limit=1";
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Array ||
            data.GetArrayLength() == 0)
        {
            return null;
        }

        var item = data[0];
        if (!item.TryGetProperty("album", out var albumElement) || albumElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var album = ReadString(albumElement, "title");
        var cover = ReadString(albumElement, "cover_xl") ?? ReadString(albumElement, "cover_big");
        var duration = ReadDouble(item, "duration");
        return album is null && cover is null && duration is null
            ? null
            : new CatalogMatch(album, cover, duration);
    }

    private async Task<CatalogMatch?> LookupItunesAsync(string title, string artist, CancellationToken cancellationToken)
    {
        var term = string.IsNullOrWhiteSpace(artist) ? title : $"{title} {artist}";
        var url = "https://itunes.apple.com/search" +
            $"?term={Uri.EscapeDataString(term)}&media=music&entity=song&limit=1&country=CN";
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("results", out var results) ||
            results.ValueKind != JsonValueKind.Array ||
            results.GetArrayLength() == 0)
        {
            return null;
        }

        var item = results[0];
        var album = ReadString(item, "collectionName");
        var artwork = ReadString(item, "artworkUrl100");
        var durationMs = ReadLong(item, "trackTimeMillis");
        var duration = durationMs is > 0 ? durationMs.Value / 1000.0 : (double?)null;
        return album is null && artwork is null && duration is null
            ? null
            : new CatalogMatch(album, artwork is null ? null : UpscaleItunesArtwork(artwork), duration);
    }

    private async Task<string?> LookupLyricsAsync(string title, string artist, CancellationToken cancellationToken)
    {
        var url = $"https://lrclib.net/api/search?track_name={Uri.EscapeDataString(title)}";
        if (!string.IsNullOrWhiteSpace(artist))
        {
            url += $"&artist_name={Uri.EscapeDataString(artist)}";
        }

        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in document.RootElement.EnumerateArray())
        {
            // 先校验歌名，再校验歌手，避免同名翻唱/伴奏的歌词被当作原曲。
            if (!Matches(title, ReadString(item, "trackName")))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(artist) &&
                !Matches(artist, ReadString(item, "artistName")))
            {
                continue;
            }

            var synced = ReadString(item, "syncedLyrics");
            if (!string.IsNullOrWhiteSpace(synced) &&
                Encoding.UTF8.GetByteCount(synced) <= MaxLyricsBytes &&
                !IsInstrumentalPlaceholder(synced))
            {
                return synced;
            }
        }

        return null;
    }

    private async Task<byte[]?> DownloadBytesAsync(string url, int maxBytes, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        if (response.Content.Headers.ContentLength is long length && length > maxBytes)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (output.Length + read > maxBytes)
            {
                return null;
            }

            output.Write(buffer, 0, read);
        }

        return output.Length == 0 ? null : output.ToArray();
    }

    private async Task<T?> SafeAsync<T>(
        Func<CancellationToken, Task<T?>> action,
        TimeSpan budget,
        CancellationToken cancellationToken,
        bool quiet = false)
        where T : class
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(budget);
        try
        {
            return await action(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (!quiet)
            {
                Report("ONLINE_LOOKUP_TIMEOUT", $"Provider exceeded {budget.TotalSeconds:0}s budget.");
            }

            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or InvalidOperationException)
        {
            if (!quiet)
            {
                Report("ONLINE_LOOKUP_PARTIAL_FAILED", ex.Message);
            }

            return null;
        }
    }

    private static string BuildKey(string title, string artist, string album) =>
        $"{title.Trim()}\u0000{artist.Trim()}\u0000{album.Trim()}".ToLowerInvariant();

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? ReadString(JsonElement element, string property)
    {
        return element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static long? ReadLong(JsonElement element, string property)
    {
        return element.TryGetProperty(property, out var value) &&
            value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt64(out var number)
            ? number
            : null;
    }

    private static double? ReadDouble(JsonElement element, string property)
    {
        return element.TryGetProperty(property, out var value) &&
            value.ValueKind == JsonValueKind.Number &&
            value.TryGetDouble(out var number) &&
            double.IsFinite(number) &&
            number > 0
            ? number
            : null;
    }

    private static string? ReadAlbumName(JsonElement song)
    {
        return song.TryGetProperty("album", out var album) && album.ValueKind == JsonValueKind.Object
            ? ReadString(album, "name")
            : null;
    }

    private static JsonElement? SelectSong(
        JsonElement songs,
        string title,
        string artist,
        string album,
        out string? albumName,
        out bool albumMatched)
    {
        albumName = null;
        albumMatched = false;
        JsonElement? matched = null;
        var bestScore = 0;
        foreach (var candidate in songs.EnumerateArray())
        {
            if (!Matches(title, ReadString(candidate, "name")))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(artist) && !Matches(artist, ReadArtistName(candidate)))
            {
                continue;
            }

            var candidateAlbum = ReadAlbumName(candidate);
            var candidateScore = string.IsNullOrWhiteSpace(album)
                ? 1
                : AlbumMatchScore(album, candidateAlbum);
            if (matched is null)
            {
                matched = candidate;
                albumName = candidateAlbum;
                albumMatched = candidateScore > 0;
                bestScore = candidateScore;
                continue;
            }

            // Live/精选/同名续作并存时，专辑完全一致的版本优先，其次才是包含匹配。
            if (candidateScore > bestScore)
            {
                matched = candidate;
                albumName = candidateAlbum;
                albumMatched = candidateScore > 0;
                bestScore = candidateScore;
                if (candidateScore == 2)
                {
                    break;
                }
            }
        }

        return matched;
    }

    private static string? ReadNestedString(JsonElement element, string property, string nested)
    {
        return element.TryGetProperty(property, out var parent) && parent.ValueKind == JsonValueKind.Object
            ? ReadString(parent, nested)
            : null;
    }

    private static long? ReadNestedLong(JsonElement element, string property, string nested)
    {
        return element.TryGetProperty(property, out var parent) && parent.ValueKind == JsonValueKind.Object
            ? ReadLong(parent, nested)
            : null;
    }

    private static string AppendImageSize(string url, string size)
    {
        return url.Contains('?') ? $"{url}&param={size}" : $"{url}?param={size}";
    }

    private static bool IsInstrumentalPlaceholder(string? lyrics)
    {
        return !string.IsNullOrWhiteSpace(lyrics) &&
            lyrics.Contains("纯音乐", StringComparison.Ordinal) &&
            lyrics.Contains("请欣赏", StringComparison.Ordinal);
    }

    private static string? ReadArtistName(JsonElement song)
    {
        if (song.TryGetProperty("artists", out var artists) &&
            artists.ValueKind == JsonValueKind.Array &&
            artists.GetArrayLength() > 0)
        {
            return ReadString(artists[0], "name");
        }

        return null;
    }

    private static bool Matches(string expected, string? actual)
    {
        var left = NormalizeForMatch(expected);
        var right = NormalizeForMatch(actual);
        if (left.Length == 0 || right.Length == 0)
        {
            return false;
        }

        return right.Contains(left, StringComparison.Ordinal) ||
            left.Contains(right, StringComparison.Ordinal);
    }

    /// <summary>
    /// 专辑名匹配打分：2 = 完全一致，1 = 包含关系，0 = 不匹配。
    /// “门尼”与“门尼Ⅱ：剧场”属于包含关系，必须让完全一致的专辑优先。
    /// </summary>
    private static int AlbumMatchScore(string expected, string? actual)
    {
        var left = NormalizeForMatch(expected);
        var right = NormalizeForMatch(actual);
        if (left.Length == 0 || right.Length == 0)
        {
            return 0;
        }

        if (string.Equals(left, right, StringComparison.Ordinal))
        {
            return 2;
        }

        return right.Contains(left, StringComparison.Ordinal) ||
            left.Contains(right, StringComparison.Ordinal)
            ? 1
            : 0;
    }

    private static string NormalizeForMatch(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var buffer = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (char.IsLetterOrDigit(character))
            {
                buffer.Append(char.ToLowerInvariant(character));
            }
        }

        return buffer.ToString();
    }

    private static string UpscaleItunesArtwork(string url)
    {
        return url.Replace("100x100bb", "600x600bb", StringComparison.Ordinal)
            .Replace("100x100", "600x600", StringComparison.Ordinal);
    }

    private void TrimCache()
    {
        if (_cache.Count < MaxCacheEntries)
        {
            return;
        }

        var now = _timeProvider.GetUtcNow();
        foreach (var key in _cache.Where(pair => pair.Value.ExpiresAt <= now).Select(pair => pair.Key).ToArray())
        {
            _cache.Remove(key);
        }

        while (_cache.Count >= MaxCacheEntries)
        {
            _cache.Remove(_cache.Keys.First());
        }
    }

    private void Report(string code, string message)
    {
        _diagnostic?.Invoke(code, message);
    }

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            // LRCLIB returns ~190 KiB of JSON without compression; gzip shrinks it to ~10 KiB.
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DesktopCompanion/0.1 (tablet-companion)");
        return client;
    }

    private sealed record CatalogMatch(string? Album, string? CoverUrl, double? DurationSeconds = null);

    private sealed record NeteaseMatch(
        string? Album,
        string? CoverUrl,
        string? Lyrics,
        double? DurationSeconds = null);

    private sealed record CacheEntry(OnlineMediaMetadata Value, DateTimeOffset ExpiresAt);
}
