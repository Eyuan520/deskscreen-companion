namespace PcCompanion.Core.Logging;

public enum LogLevel
{
    Debug,
    Information,
    Warning,
    Error
}

public sealed class RollingFileLogger : IDisposable
{
    public const long MaxFileBytes = 5 * 1024 * 1024;

    private readonly object _gate = new();
    private readonly string _filePath;
    private StreamWriter? _writer;

    public RollingFileLogger(string filePath)
    {
        _filePath = filePath;
    }

    public string FilePath => _filePath;

    public void Log(LogLevel level, string message)
    {
        lock (_gate)
        {
            try
            {
                var line = $"{DateTimeOffset.UtcNow:O} [{level}] {message}{Environment.NewLine}";
                var byteCount = System.Text.Encoding.UTF8.GetByteCount(line);
                EnsureWriter(byteCount);
                _writer!.Write(line);
                _writer.Flush();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                DiagnoseLastWriteError = ex.Message;
            }
        }
    }

    public string? DiagnoseLastWriteError { get; private set; }

    public void Dispose()
    {
        lock (_gate)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    private void EnsureWriter(int incomingBytes)
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (_writer is not null)
        {
            var nextLength = _writer.BaseStream.Length + incomingBytes;
            if (nextLength <= MaxFileBytes)
            {
                return;
            }

            _writer.Dispose();
            _writer = null;
            Rotate();
        }
        else if (File.Exists(_filePath) && new FileInfo(_filePath).Length + incomingBytes > MaxFileBytes)
        {
            Rotate();
        }

        _writer = new StreamWriter(
            _filePath,
            append: true,
            encoding: new System.Text.UTF8Encoding(false))
        {
            AutoFlush = true
        };
    }

    private void Rotate()
    {
        var backupPath = _filePath + ".old";
        if (File.Exists(backupPath))
        {
            File.Delete(backupPath);
        }

        if (File.Exists(_filePath))
        {
            File.Move(_filePath, backupPath);
        }
    }
}
