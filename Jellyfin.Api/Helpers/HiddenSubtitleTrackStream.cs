// SlopTank modification notice: added or changed by SlopTank on 2026-12-05, 2026-12-24, 2026-12-27.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Api.Helpers;

/// <summary>
/// A read-only view of an MP4 file in which a player does not see the subtitle tracks.
/// </summary>
/// <remarks>
/// A browser parses every sample table entry of every track before it shows the first frame, so a title with many
/// embedded subtitle tracks starts seconds late even though the web player loads subtitles separately. This stream
/// reports the box type of each subtitle track as <c>free</c>, which readers skip. Sizes and offsets are unchanged,
/// so byte ranges keep their meaning, and the file itself is never written.
/// </remarks>
public sealed class HiddenSubtitleTrackStream : Stream
{
    // The movie box is read into memory. Real ones are a few megabytes; anything past this is not a readable file.
    private const int MaxMovieBoxBytes = 128 * 1024 * 1024;

    private const int BoxHeaderBytes = 8;

    private const int LargeBoxHeaderBytes = 16;

    private readonly Stream _file;

    private readonly IReadOnlyList<long> _typeOffsets;

    /// <summary>
    /// Initializes a new instance of the <see cref="HiddenSubtitleTrackStream"/> class.
    /// </summary>
    /// <param name="file">The seekable file stream, which this stream then owns.</param>
    /// <param name="typeOffsets">The positions of the box types to report as free, from <see cref="FindSubtitleTrackTypeOffsets"/>.</param>
    public HiddenSubtitleTrackStream(Stream file, IReadOnlyList<long> typeOffsets)
    {
        _file = file;
        _typeOffsets = typeOffsets;
    }

    /// <inheritdoc />
    public override bool CanRead => true;

    /// <inheritdoc />
    public override bool CanSeek => true;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length => _file.Length;

    /// <inheritdoc />
    public override long Position
    {
        get => _file.Position;
        set => _file.Position = value;
    }

    /// <summary>
    /// Finds where the box type of each subtitle track is written.
    /// </summary>
    /// <param name="file">A seekable stream over the whole file.</param>
    /// <returns>The positions, or none when the file is not an unfragmented MP4 or has no subtitle track.</returns>
    /// <exception cref="InvalidDataException">The file starts like an MP4 but its box sizes cannot be followed.</exception>
    public static IReadOnlyList<long> FindSubtitleTrackTypeOffsets(Stream file)
    {
        ArgumentNullException.ThrowIfNull(file);

        var header = new byte[LargeBoxHeaderBytes];
        var fileLength = file.Length;
        long position = 0;
        while (position + BoxHeaderBytes <= fileLength)
        {
            file.Position = position;
            var headerBytes = file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            var type = header.AsSpan(4, 4);
            if (position == 0 && !type.SequenceEqual("ftyp"u8))
            {
                break;
            }

            var (size, headerLength) = ReadBoxSize(header.AsSpan(0, headerBytes), fileLength - position);
            if (type.SequenceEqual("moov"u8))
            {
                if (size > MaxMovieBoxBytes)
                {
                    throw new InvalidDataException($"The movie box claims {size} bytes.");
                }

                var movie = new byte[size - headerLength];
                file.Position = position + headerLength;
                file.ReadExactly(movie);
                return FindInMovie(movie, position + headerLength);
            }

            position += size;
        }

        return Array.Empty<long>();
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
        => Read(buffer.AsSpan(offset, count));

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        var start = _file.Position;
        var read = _file.Read(buffer);
        Hide(start, buffer[..read]);
        return read;
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var start = _file.Position;
        var read = await _file.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        Hide(start, buffer.Span[..read]);
        return read;
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin)
        => _file.Seek(offset, origin);

    /// <inheritdoc />
    public override void Flush()
    {
        // Nothing is ever written.
    }

    /// <inheritdoc />
    public override void SetLength(long value)
        => throw new NotSupportedException("The stream is read-only.");

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count)
        => throw new NotSupportedException("The stream is read-only.");

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        await _file.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _file.Dispose();
        }

        base.Dispose(disposing);
    }

    private static (long Size, int HeaderLength) ReadBoxSize(ReadOnlySpan<byte> header, long remaining)
    {
        if (header.Length < BoxHeaderBytes)
        {
            throw new InvalidDataException("A box header is cut short.");
        }

        long size = BinaryPrimitives.ReadUInt32BigEndian(header);
        var headerLength = BoxHeaderBytes;
        if (size == 1)
        {
            if (header.Length < LargeBoxHeaderBytes)
            {
                throw new InvalidDataException("A large box header is cut short.");
            }

            size = BinaryPrimitives.ReadInt64BigEndian(header[BoxHeaderBytes..]);
            headerLength = LargeBoxHeaderBytes;
        }
        else if (size == 0)
        {
            // The box runs to the end of what contains it.
            size = remaining;
        }

        if (size < headerLength || size > remaining)
        {
            throw new InvalidDataException($"A box claims {size} bytes where {remaining} remain.");
        }

        return (size, headerLength);
    }

    private static List<(int Start, int Body, int End)> Children(ReadOnlySpan<byte> data, int start, int end, ReadOnlySpan<byte> type)
    {
        var found = new List<(int Start, int Body, int End)>();
        var position = start;
        while (position + BoxHeaderBytes <= end)
        {
            var (size, headerLength) = ReadBoxSize(data[position..end], end - position);
            if (data.Slice(position + 4, 4).SequenceEqual(type))
            {
                found.Add((position, position + headerLength, position + (int)size));
            }

            position += (int)size;
        }

        return found;
    }

    private static List<long> FindInMovie(ReadOnlySpan<byte> movie, long movieOffset)
    {
        var offsets = new List<long>();

        // A fragmented file refers to its tracks from every fragment, so none of them is hidden.
        if (Children(movie, 0, movie.Length, "mvex"u8).Count > 0)
        {
            return offsets;
        }

        foreach (var track in Children(movie, 0, movie.Length, "trak"u8))
        {
            foreach (var media in Children(movie, track.Body, track.End, "mdia"u8))
            {
                foreach (var handler in Children(movie, media.Body, media.End, "hdlr"u8))
                {
                    // Version and flags, then a predefined field, then the handler type.
                    var typeAt = handler.Body + 8;
                    if (typeAt + 4 > handler.End)
                    {
                        throw new InvalidDataException("A handler box is cut short.");
                    }

                    var handlerType = movie.Slice(typeAt, 4);
                    if (handlerType.SequenceEqual("sbtl"u8) || handlerType.SequenceEqual("subt"u8))
                    {
                        offsets.Add(movieOffset + track.Start + 4);
                    }
                }
            }
        }

        return offsets;
    }

    private void Hide(long start, Span<byte> data)
    {
        var replacement = "free"u8;
        foreach (var offset in _typeOffsets)
        {
            var from = Math.Max(offset - start, 0);
            var to = Math.Min(offset + replacement.Length - start, data.Length);
            for (var i = from; i < to; i++)
            {
                data[(int)i] = replacement[(int)(start + i - offset)];
            }
        }
    }
}
