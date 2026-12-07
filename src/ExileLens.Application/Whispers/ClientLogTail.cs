using System.Text;

namespace ExileLens.Application.Whispers;

/// <summary>Decides from the raw characters whether a log line is kept; skipped lines are never turned into strings.</summary>
public delegate bool LogLineFilter(ReadOnlySpan<char> line);

/// <summary>
/// Follows a growing log file from its current end: each <see cref="ReadNewLines"/> returns only complete lines written
/// since the previous call. The game keeps Client.txt open and appends to it (it can reach hundreds of MB), so the file
/// is opened shared, never read from the start, and only the new bytes are decoded. A shrunk or replaced file (log
/// cleared) is followed from its new start.
/// </summary>
public sealed class ClientLogTail : IDisposable
{
    /// <summary>Upper bound of bytes read per call: a burst after a long pause is caught up over several polls.</summary>
    internal const int MaxReadBytes = 256 * 1024;

    private readonly string _path;
    private readonly Decoder _decoder = new UTF8Encoding(false).GetDecoder();
    private readonly StringBuilder _partial = new(256);
    private FileStream? _stream;
    private long _position = -1;
    private byte[]? _bytes;
    private char[]? _chars;

    public ClientLogTail(string path)
    {
        _path = path;
    }

    public string Path => _path;

    /// <summary>True once the file was found and opened.</summary>
    public bool IsOpen => _stream is not null;

    /// <summary>
    /// Appends the complete lines written since the last call to <paramref name="lines"/> (none on the first call, which
    /// only moves to the end). Returns false while the file does not exist or cannot be read.
    /// </summary>
    public bool ReadNewLines(List<string> lines, LogLineFilter? filter = null)
    {
        try
        {
            if (_stream is null)
            {
                if (!File.Exists(_path))
                {
                    return false;
                }

                _stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);

                // First open: start at the end, the history is not news.
                if (_position < 0)
                {
                    _position = _stream.Length;
                    return true;
                }
            }

            var length = _stream.Length;
            if (length < _position)
            {
                // Cleared or rotated: follow from the new start, dropping any half line from before.
                _position = 0;
                _partial.Clear();
                _decoder.Reset();
            }

            if (length == _position)
            {
                return true;
            }

            _bytes ??= new byte[16 * 1024];
            _chars ??= new char[_bytes.Length + 1];
            _stream.Position = _position;
            var remaining = Math.Min(length - _position, MaxReadBytes);
            while (remaining > 0)
            {
                var read = _stream.Read(_bytes, 0, (int)Math.Min(_bytes.Length, remaining));
                if (read <= 0)
                {
                    break;
                }

                _position += read;
                remaining -= read;
                var count = _decoder.GetChars(_bytes, 0, read, _chars, 0, flush: false);
                Split(_chars.AsSpan(0, count), lines, filter);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Locked, moved or on a disconnected drive: reopen on the next poll, keeping the position.
            _stream?.Dispose();
            _stream = null;
            return false;
        }
    }

    private void Split(ReadOnlySpan<char> chars, List<string> lines, LogLineFilter? filter)
    {
        while (!chars.IsEmpty)
        {
            var newline = chars.IndexOf('\n');
            if (newline < 0)
            {
                _partial.Append(chars);
                return;
            }

            var piece = chars[..newline];
            if (piece.Length > 0 && piece[^1] == '\r')
            {
                piece = piece[..^1];
            }

            if (_partial.Length > 0)
            {
                // A line split across two reads (its "\r" may have ended the first one).
                _partial.Append(piece);
                if (_partial[^1] == '\r')
                {
                    _partial.Length--;
                }

                var joined = _partial.ToString();
                _partial.Clear();
                if (filter is null || filter(joined))
                {
                    lines.Add(joined);
                }
            }
            else if (!piece.IsEmpty && (filter is null || filter(piece)))
            {
                lines.Add(piece.ToString());
            }

            chars = chars[(newline + 1)..];
        }
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
    }
}
