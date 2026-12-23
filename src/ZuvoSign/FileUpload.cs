using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace ZuvoSign;

/// <summary>
/// A file to send: from a path, a stream or bytes. Files go as multipart/form-data, each in a part named "file";
/// at most 10 files of 50 MB each, checked before anything is sent.
/// </summary>
public sealed class FileUpload
{
    /// <summary>The largest file the API takes: 50 MB.</summary>
    public const long MaxFileBytes = 50L * 1024 * 1024;

    /// <summary>The most files in one request: 10.</summary>
    public const int MaxFiles = 10;

    /// <summary>The name used when none is known.</summary>
    public const string DefaultFileName = "document.pdf";

    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".p7m"] = "application/pkcs7-mime",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".doc"] = "application/msword",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
    };

    private readonly string? _path;
    private readonly ReadOnlyMemory<byte> _bytes;
    private readonly Stream? _stream;
    private readonly bool _ownsStream;

    private FileUpload(string fileName, string? contentType, string? path, ReadOnlyMemory<byte> bytes, Stream? stream, bool ownsStream)
    {
        FileName = fileName;
        ContentType = contentType ?? TypeOf(fileName);
        _path = path;
        _bytes = bytes;
        _stream = stream;
        _ownsStream = ownsStream;
    }

    /// <summary>The file name sent to the API.</summary>
    public string FileName { get; }

    /// <summary>The part's Content-Type (from the file name's extension unless given).</summary>
    public string ContentType { get; }

    /// <summary>A file on disk. It is read while the request is sent, not before.</summary>
    /// <param name="path">The file's path.</param>
    /// <param name="fileName">The name to send; default the file's own name.</param>
    /// <param name="contentType">The type to send; default from the extension.</param>
    /// <returns>The file to send.</returns>
    public static FileUpload FromPath(string path, string? fileName = null, string? contentType = null)
    {
        if (string.IsNullOrEmpty(path))
        {
            throw new ZuvoSignConfigurationException("A file path is required.", "invalid_file", "file");
        }

        var name = fileName ?? Path.GetFileName(path);
        return new FileUpload(string.IsNullOrEmpty(name) ? DefaultFileName : name, contentType, path, default, null, false);
    }

    /// <summary>Bytes in memory.</summary>
    /// <param name="data">The file's bytes.</param>
    /// <param name="fileName">The name to send; default document.pdf.</param>
    /// <param name="contentType">The type to send; default from the extension.</param>
    /// <returns>The file to send.</returns>
    public static FileUpload FromBytes(ReadOnlyMemory<byte> data, string fileName = DefaultFileName, string? contentType = null)
        => new(string.IsNullOrEmpty(fileName) ? DefaultFileName : fileName, contentType, null, data, null, false);

    /// <summary>
    /// A stream. A stream that can seek is sent from where it stands, without a copy, and rewound for a retry; one that
    /// cannot seek is read once into memory (so a retry can send it again). The stream is left open unless
    /// <paramref name="ownsStream"/> is true.
    /// </summary>
    /// <param name="stream">The stream to read.</param>
    /// <param name="fileName">The name to send; default the FileStream's own name, else document.pdf.</param>
    /// <param name="contentType">The type to send; default from the extension.</param>
    /// <param name="ownsStream">True to have the library dispose the stream when the request ends.</param>
    /// <returns>The file to send.</returns>
    public static FileUpload FromStream(Stream stream, string? fileName = null, string? contentType = null, bool ownsStream = false)
    {
        if (stream is null)
        {
            throw new ZuvoSignConfigurationException("A stream is required.", "invalid_file", "file");
        }

        if (!stream.CanRead)
        {
            throw new ZuvoSignConfigurationException("The stream cannot be read.", "invalid_file", "file");
        }

        var name = fileName;
        if (string.IsNullOrEmpty(name) && stream is FileStream fs && !string.IsNullOrEmpty(fs.Name) && fs.Name[0] != '[')
        {
            name = Path.GetFileName(fs.Name);
        }

        return new FileUpload(string.IsNullOrEmpty(name) ? DefaultFileName : name!, contentType, null, default, stream, ownsStream);
    }

    internal static string TypeOf(string fileName)
        => Types.TryGetValue(Path.GetExtension(fileName), out var t) ? t : "application/octet-stream";

    /// <summary>The name as it goes in the part header: no quote, backslash, CR or LF.</summary>
    internal string SafeName
    {
        get
        {
            var safe = new string(FileName.Where(c => c is not ('"' or '\r' or '\n' or '\\')).ToArray());
            return safe.Length == 0 ? DefaultFileName : safe;
        }
    }

    /// <summary>Checks the size and makes what each try sends.</summary>
    internal async Task<PreparedFile> PrepareAsync(CancellationToken cancellationToken)
    {
        if (_path is not null)
        {
            var info = new FileInfo(_path);
            if (!info.Exists)
            {
                throw new ZuvoSignConfigurationException($"No file at {_path}.", "invalid_file", "file");
            }

            CheckSize(info.Length, FileName);
            return new PreparedFile(this, info.Length, _path, default, null, 0, null);
        }

        if (_stream is null)
        {
            CheckSize(_bytes.Length, FileName);
            return new PreparedFile(this, _bytes.Length, null, _bytes, null, 0, null);
        }

        if (_stream.CanSeek)
        {
            var start = _stream.Position;
            var length = _stream.Length - start;
            CheckSize(length, FileName);
            return new PreparedFile(this, length, null, default, _stream, start, _ownsStream ? _stream : null);
        }

        // A stream that cannot seek is read once, with the limit checked as it is read: the only copy.
        var buffer = new MemoryStream();
        var chunk = new byte[81920];
        while (true)
        {
#if NETSTANDARD2_0
            var read = await _stream.ReadAsync(chunk, 0, chunk.Length, cancellationToken).ConfigureAwait(false);
#else
            var read = await _stream.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false);
#endif
            if (read == 0)
            {
                break;
            }

            buffer.Write(chunk, 0, read);
            CheckSize(buffer.Length, FileName);
        }

        if (_ownsStream)
        {
#if NETSTANDARD2_0
            _stream.Dispose();
#else
            await _stream.DisposeAsync().ConfigureAwait(false);
#endif
        }

        return new PreparedFile(this, buffer.Length, null, new ReadOnlyMemory<byte>(buffer.GetBuffer(), 0, (int)buffer.Length), null, 0, null);
    }

    private static void CheckSize(long size, string name)
    {
        if (size > MaxFileBytes)
        {
            throw new ZuvoSignConfigurationException(
                $"{name} is {(size / 1024.0 / 1024.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} MB; the API takes files of at most 50 MB.",
                "file_too_large",
                "file");
        }
    }
}

/// <summary>A file checked and ready: each try makes new content from it.</summary>
internal sealed class PreparedFile
{
    private readonly string? _path;
    private readonly ReadOnlyMemory<byte> _bytes;
    private readonly Stream? _stream;
    private readonly long _start;

    public PreparedFile(FileUpload file, long length, string? path, ReadOnlyMemory<byte> bytes, Stream? stream, long start, Stream? owned)
    {
        File = file;
        Length = length;
        _path = path;
        _bytes = bytes;
        _stream = stream;
        _start = start;
        Owned = owned;
    }

    public FileUpload File { get; }

    public long Length { get; }

    /// <summary>A stream the library must dispose when the request ends.</summary>
    public Stream? Owned { get; }

    public HttpContent CreateContent() => new FileContent(this);

    private sealed class FileContent : HttpContent
    {
        private readonly PreparedFile _file;

        public FileContent(PreparedFile file) => _file = file;

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => WriteAsync(stream, CancellationToken.None);

#if !NETSTANDARD2_0
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) => WriteAsync(stream, cancellationToken);
#endif

        protected override bool TryComputeLength(out long length)
        {
            length = _file.Length;
            return true;
        }

        private async Task WriteAsync(Stream target, CancellationToken cancellationToken)
        {
            var f = _file;
            if (f._path is not null)
            {
                using var source = new FileStream(f._path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await CopyExactlyAsync(source, target, f.Length, cancellationToken).ConfigureAwait(false);
            }
            else if (f._stream is not null)
            {
                f._stream.Position = f._start;
                await CopyExactlyAsync(f._stream, target, f.Length, cancellationToken).ConfigureAwait(false);
            }
            else
            {
#if NETSTANDARD2_0
                var array = f._bytes.ToArray();
                await target.WriteAsync(array, 0, array.Length, cancellationToken).ConfigureAwait(false);
#else
                await target.WriteAsync(f._bytes, cancellationToken).ConfigureAwait(false);
#endif
            }
        }

        private static async Task CopyExactlyAsync(Stream source, Stream target, long length, CancellationToken cancellationToken)
        {
            var buffer = new byte[81920];
            var left = length;
            while (left > 0)
            {
#if NETSTANDARD2_0
                var read = await source.ReadAsync(buffer, 0, (int)Math.Min(buffer.Length, left), cancellationToken).ConfigureAwait(false);
#else
                var read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancellationToken).ConfigureAwait(false);
#endif
                if (read == 0)
                {
                    throw new IOException("The file became shorter while it was being sent.");
                }

#if NETSTANDARD2_0
                await target.WriteAsync(buffer, 0, read, cancellationToken).ConfigureAwait(false);
#else
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
#endif
                left -= read;
            }
        }
    }
}
