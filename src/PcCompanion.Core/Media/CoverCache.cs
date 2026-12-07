using System.Security.Cryptography;

namespace PcCompanion.Core.Media;

public sealed record CachedCover(string CoverId, string MimeType, byte[] Data, int Width = 0, int Height = 0);

public sealed class CoverCache : IDisposable
{
    public const string MimeType = "image/jpeg";
    private readonly string _directory;
    private readonly int _maxEntries;
    private readonly long _maxBytes;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public CoverCache(string directory, int maxEntries = 128, long maxBytes = 8 * 1024 * 1024)
    {
        if (maxEntries < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEntries));
        }

        if (maxBytes < CoverTranscoder.MaxBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        }

        _directory = directory;
        _maxEntries = maxEntries;
        _maxBytes = maxBytes;
    }

    public async Task<CachedCover?> GetOrAddAsync(byte[] sourceBytes, CancellationToken cancellationToken = default)
    {
        var jpeg = await Task.Run(() => CoverTranscoder.TranscodeWithDimensions(sourceBytes), cancellationToken).ConfigureAwait(false);
        if (jpeg is null)
        {
            return null;
        }

        var coverId = ComputeCoverId(jpeg.Data);
        var path = GetPath(coverId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_directory);
            if (!File.Exists(path))
            {
                var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    await File.WriteAllBytesAsync(temporaryPath, jpeg.Data, cancellationToken).ConfigureAwait(false);
                    File.Move(temporaryPath, path, overwrite: true);
                }
                finally
                {
                    if (File.Exists(temporaryPath))
                    {
                        File.Delete(temporaryPath);
                    }
                }
            }

            Cleanup(path);
            return new CachedCover(coverId, MimeType, jpeg.Data, jpeg.Width, jpeg.Height);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CachedCover?> GetAsync(string coverId, CancellationToken cancellationToken = default)
    {
        if (!IsValidCoverId(coverId))
        {
            return null;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var path = GetPath(coverId);
            if (!File.Exists(path))
            {
                return null;
            }

            var data = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            if (data.Length == 0 || data.Length > CoverTranscoder.MaxBytes)
            {
                return null;
            }

            var dimensions = CoverTranscoder.GetDimensions(data);
            if (dimensions is not { } size ||
                size.Width < 1 ||
                size.Height < 1 ||
                Math.Max(size.Width, size.Height) > CoverTranscoder.MaxDimension)
            {
                return null;
            }

            return new CachedCover(coverId, MimeType, data, size.Width, size.Height);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public static string ComputeCoverId(byte[] jpegBytes)
    {
        ArgumentNullException.ThrowIfNull(jpegBytes);
        return Convert.ToHexString(SHA256.HashData(jpegBytes)).ToLowerInvariant();
    }

    public static bool IsValidCoverId(string? coverId)
    {
        return coverId is { Length: 64 } && coverId.All(Uri.IsHexDigit);
    }

    public void Dispose()
    {
        _gate.Dispose();
    }

    private string GetPath(string coverId)
    {
        if (!IsValidCoverId(coverId))
        {
            throw new ArgumentException("Cover id must be a SHA-256 hex string.", nameof(coverId));
        }

        return Path.Combine(_directory, coverId + ".jpg");
    }

    private void Cleanup(string protectedPath)
    {
        try
        {
            var files = new DirectoryInfo(_directory)
                .GetFiles("*.jpg")
                .OrderBy(file => file.LastWriteTimeUtc)
                .ThenBy(file => file.Name, StringComparer.Ordinal)
                .ToList();
            var totalBytes = files.Sum(file => file.Length);
            var protectedName = Path.GetFileName(protectedPath);
            for (var index = 0; index < files.Count;)
            {
                if (files.Count <= _maxEntries && totalBytes <= _maxBytes)
                {
                    break;
                }

                var file = files[index];
                if (string.Equals(file.Name, protectedName, StringComparison.Ordinal))
                {
                    index++;
                    continue;
                }

                file.Delete();
                files.RemoveAt(index);
                totalBytes -= file.Length;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
