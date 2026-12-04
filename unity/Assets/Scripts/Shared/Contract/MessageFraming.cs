#nullable disable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Serene.Shared.Contract
{
    // One message = 4-byte little-endian unsigned length + UTF-8 JSON body (message-contract 3.2).
    // The receiver drops the connection when a frame is larger than MaxBodyBytes.
    // Not thread-safe: a channel must serialize its writes and its reads.
    public static class MessageFraming
    {
        public const int HeaderSize = 4;
        public const int MaxBodyBytes = 1024 * 1024;

        // Header and body in one buffer, so one Write call puts the whole frame on the stream.
        public static byte[] Frame(byte[] body)
        {
            if (body == null) throw new ArgumentNullException(nameof(body));
            if (body.Length > MaxBodyBytes) throw new FrameTooLargeException(body.Length);
            var frame = new byte[HeaderSize + body.Length];
            WriteHeader(frame, (uint)body.Length);
            Buffer.BlockCopy(body, 0, frame, HeaderSize, body.Length);
            return frame;
        }

        public static void Write(Stream stream, byte[] body)
        {
            byte[] frame = Frame(body);
            stream.Write(frame, 0, frame.Length);
            stream.Flush();
        }

        public static async Task WriteAsync(Stream stream, byte[] body, CancellationToken cancellationToken = default)
        {
            byte[] frame = Frame(body);
            await stream.WriteAsync(frame, 0, frame.Length, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        // Returns null when the stream ends cleanly between messages. A stream that ends inside a frame
        // raises EndOfStreamException; an oversized length raises FrameTooLargeException before the body is read.
        public static byte[] Read(Stream stream)
        {
            var header = new byte[HeaderSize];
            int got = Fill(stream, header);
            if (got == 0) return null;
            if (got < HeaderSize) throw new EndOfStreamException("The stream ended inside a frame header.");
            var body = new byte[CheckedLength(header)];
            if (Fill(stream, body) < body.Length) throw new EndOfStreamException("The stream ended inside a frame body.");
            return body;
        }

        public static async Task<byte[]> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
        {
            var header = new byte[HeaderSize];
            int got = await FillAsync(stream, header, cancellationToken).ConfigureAwait(false);
            if (got == 0) return null;
            if (got < HeaderSize) throw new EndOfStreamException("The stream ended inside a frame header.");
            var body = new byte[CheckedLength(header)];
            if (await FillAsync(stream, body, cancellationToken).ConfigureAwait(false) < body.Length)
                throw new EndOfStreamException("The stream ended inside a frame body.");
            return body;
        }

        static void WriteHeader(byte[] buffer, uint length)
        {
            buffer[0] = (byte)length;
            buffer[1] = (byte)(length >> 8);
            buffer[2] = (byte)(length >> 16);
            buffer[3] = (byte)(length >> 24);
        }

        static int CheckedLength(byte[] header)
        {
            uint length = header[0] | (uint)header[1] << 8 | (uint)header[2] << 16 | (uint)header[3] << 24;
            if (length > MaxBodyBytes) throw new FrameTooLargeException(length);
            return (int)length;
        }

        static int Fill(Stream stream, byte[] buffer)
        {
            int total = 0;
            while (total < buffer.Length)
            {
                int read = stream.Read(buffer, total, buffer.Length - total);
                if (read == 0) break;
                total += read;
            }
            return total;
        }

        static async Task<int> FillAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
        {
            int total = 0;
            while (total < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer, total, buffer.Length - total, cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                total += read;
            }
            return total;
        }
    }

    public sealed class FrameTooLargeException : IOException
    {
        public FrameTooLargeException(long length)
            : base($"Frame body of {length} bytes exceeds the {MessageFraming.MaxBodyBytes}-byte limit.")
        {
            Length = length;
        }

        public long Length { get; }
    }
}
