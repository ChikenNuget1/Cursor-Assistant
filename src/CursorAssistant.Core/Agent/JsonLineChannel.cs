using System.Text.Json;

namespace CursorAssistant.Core.Agent;

/// <summary>A bidirectional stream of <see cref="AgentMessage"/>s.</summary>
public interface IMessageChannel
{
    Task SendAsync(AgentMessage message, CancellationToken cancellationToken);

    /// <summary>Returns the next message, or null when the other side has closed the connection.</summary>
    Task<AgentMessage?> ReceiveAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Newline-delimited JSON over a byte stream (a named pipe). JSON never contains a raw newline, so
/// framing is unambiguous. Oversized, malformed, or unknown messages raise instead of being guessed at.
/// </summary>
public sealed class JsonLineChannel : IMessageChannel, IDisposable
{
    private static readonly byte[] Newline = [(byte)'\n'];

    private readonly Stream _stream;
    private readonly int _maxMessageBytes;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private byte[] _buffer = new byte[64 * 1024];
    private int _start;
    private int _end;

    public JsonLineChannel(Stream stream, int maxMessageBytes = AgentProtocol.MaxMessageBytes)
    {
        _stream = stream;
        _maxMessageBytes = maxMessageBytes;
    }

    public async Task SendAsync(AgentMessage message, CancellationToken cancellationToken)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(message, AgentProtocol.JsonOptions);
        if (json.Length > _maxMessageBytes)
        {
            throw new InvalidOperationException($"The message is larger than {_maxMessageBytes} bytes.");
        }

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(json, cancellationToken).ConfigureAwait(false);
            await _stream.WriteAsync(Newline, cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<AgentMessage?> ReceiveAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            int newline = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
            if (newline >= 0)
            {
                int length = newline - _start;
                var line = new ReadOnlyMemory<byte>(_buffer, _start, length);
                _start = newline + 1;
                if (length == 0)
                {
                    continue;
                }

                return JsonSerializer.Deserialize<AgentMessage>(line.Span, AgentProtocol.JsonOptions)
                    ?? throw new InvalidDataException("Received an empty message.");
            }

            if (_end - _start >= _maxMessageBytes)
            {
                throw new InvalidDataException($"An incoming message exceeded {_maxMessageBytes} bytes.");
            }

            MakeRoom();
            int read = await _stream.ReadAsync(_buffer.AsMemory(_end), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            _end += read;
        }
    }

    public void Dispose() => _writeLock.Dispose();

    private void MakeRoom()
    {
        if (_start > 0)
        {
            Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
            _end -= _start;
            _start = 0;
        }

        if (_end == _buffer.Length)
        {
            Array.Resize(ref _buffer, Math.Min(_buffer.Length * 2, _maxMessageBytes + 1));
        }
    }
}
