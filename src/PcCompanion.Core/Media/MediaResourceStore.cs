using System.Security.Cryptography;

namespace PcCompanion.Core.Media;

public enum MediaResourceKind
{
    Cover,
    Lyrics
}

public sealed record MediaResource(MediaResourceKind Kind, string Id, string ContentType, byte[] Data);

/// <summary>
/// Stores tablet-downloadable media resources (high-resolution cover art and LRC text)
/// in memory, keyed by a content hash so URLs stay stable across republishes.
/// </summary>
public sealed class MediaResourceStore
{
    public const int MaxCoverBytes = 8 * 1024 * 1024;
    public const int MaxLyricBytes = 512 * 1024;

    private const int MaxEntries = 64;
    private const long MaxTotalBytes = 64L * 1024 * 1024;

    private readonly object _gate = new();
    private readonly Dictionary<(MediaResourceKind Kind, string Id), LinkedListNode<MediaResource>> _nodes = new();
    private readonly LinkedList<MediaResource> _order = new();
    private long _totalBytes;

    public MediaResource? Get(MediaResourceKind kind, string id)
    {
        if (!IsValidId(id))
        {
            return null;
        }

        lock (_gate)
        {
            if (!_nodes.TryGetValue((kind, id), out var node))
            {
                return null;
            }

            _order.Remove(node);
            _order.AddFirst(node);
            return node.Value;
        }
    }

    public string Put(MediaResourceKind kind, byte[] data, string contentType)
    {
        ArgumentNullException.ThrowIfNull(data);
        var limit = kind == MediaResourceKind.Cover ? MaxCoverBytes : MaxLyricBytes;
        if (data.Length == 0 || data.Length > limit)
        {
            throw new ArgumentOutOfRangeException(nameof(data), $"Resource must be between 1 and {limit} bytes.");
        }

        var id = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        lock (_gate)
        {
            if (_nodes.TryGetValue((kind, id), out var existing))
            {
                _order.Remove(existing);
                _order.AddFirst(existing);
                return id;
            }

            var node = _order.AddFirst(new MediaResource(kind, id, contentType, data));
            _nodes[(kind, id)] = node;
            _totalBytes += data.Length;
            Trim();
            return id;
        }
    }

    public static bool IsValidId(string? id)
    {
        return id is { Length: 64 } && id.All(Uri.IsHexDigit);
    }

    private void Trim()
    {
        while (_nodes.Count > MaxEntries || _totalBytes > MaxTotalBytes)
        {
            var last = _order.Last;
            if (last is null)
            {
                return;
            }

            _order.RemoveLast();
            _nodes.Remove((last.Value.Kind, last.Value.Id));
            _totalBytes -= last.Value.Data.Length;
        }
    }
}
