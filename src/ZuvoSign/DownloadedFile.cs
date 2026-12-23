using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace ZuvoSign;

/// <summary>
/// A file the API sent back (envelopes download): a stream to read once, the file name the API gave and its type.
/// Dispose it when done (await using), which closes the connection's stream.
/// </summary>
public sealed class DownloadedFile : IAsyncDisposable, IDisposable
{
    private readonly HttpResponseMessage? _response;
    private int _used;

    internal DownloadedFile(Stream content, string fileName, string contentType, long? length, HttpResponseMessage? response)
    {
        Content = content;
        FileName = fileName;
        ContentType = contentType;
        Length = length;
        _response = response;
    }

    /// <summary>The file's bytes as they arrive. It can be read once.</summary>
    public Stream Content { get; }

    /// <summary>The file name from the Content-Disposition header (only the name, never a folder), else "download".</summary>
    public string FileName { get; }

    /// <summary>The Content-Type of the answer, without parameters (application/pdf, application/zip).</summary>
    public string ContentType { get; }

    /// <summary>The length in bytes when the API said it.</summary>
    public long? Length { get; }

    /// <summary>
    /// Writes the file. A path that is a folder gets the API's file name. Refuses to replace a file unless
    /// <paramref name="overwrite"/> is true.
    /// </summary>
    /// <param name="path">A file path, or a folder.</param>
    /// <param name="overwrite">True to replace a file that is there.</param>
    /// <param name="cancellationToken">Stops the copy.</param>
    /// <returns>The path written.</returns>
    public async Task<string> SaveToAsync(string path, bool overwrite = false, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(path))
        {
            throw new ZuvoSignConfigurationException("A path is required.", "invalid_option", "path");
        }

        var target = Directory.Exists(path) ? Path.Combine(path, FileName) : path;
        if (!overwrite && File.Exists(target))
        {
            throw new ZuvoSignConfigurationException($"{target} already exists. Pass overwrite: true to replace it.", "file_exists", "path");
        }

        TakeOnce();
        FileStream file;
        try
        {
            file = new FileStream(target, overwrite ? FileMode.Create : FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
        }
        catch (IOException e) when (!overwrite && File.Exists(target))
        {
            throw new ZuvoSignConfigurationException($"{target} already exists. Pass overwrite: true to replace it.", "file_exists", "path", e);
        }

        using (file)
        {
            await Content.CopyToAsync(file, 81920, cancellationToken).ConfigureAwait(false);
        }

        return target;
    }

    /// <summary>Reads the whole file into memory.</summary>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>The bytes.</returns>
    public async Task<byte[]> ReadAllBytesAsync(CancellationToken cancellationToken = default)
    {
        TakeOnce();
        using var memory = Length is long n && n > 0 && n <= int.MaxValue ? new MemoryStream((int)n) : new MemoryStream();
        await Content.CopyToAsync(memory, 81920, cancellationToken).ConfigureAwait(false);
        return memory.ToArray();
    }

    private void TakeOnce()
    {
        if (Interlocked.Exchange(ref _used, 1) == 1)
        {
            throw new ZuvoSignConfigurationException("The downloaded file was already read. Download it again to read it twice.", "invalid_option");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Content.Dispose();
        _response?.Dispose();
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        Dispose();
        return default;
    }

    /// <summary>The name in a Content-Disposition header: only the last part of it, so it can never point into a folder.</summary>
    internal static string? FileNameOf(string? disposition)
    {
        if (string.IsNullOrEmpty(disposition))
        {
            return null;
        }

        foreach (var part in disposition!.Split(';'))
        {
            var p = part.Trim();
            var eq = p.IndexOf('=');
            if (eq <= 0 || !string.Equals(p.Substring(0, eq).Trim(), "filename", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = p.Substring(eq + 1).Trim().Trim('"');
            var slash = Math.Max(value.LastIndexOf('/'), value.LastIndexOf('\\'));
            var name = slash >= 0 ? value.Substring(slash + 1) : value;
            return name.Length == 0 || name is "." or ".." ? null : name;
        }

        return null;
    }
}
