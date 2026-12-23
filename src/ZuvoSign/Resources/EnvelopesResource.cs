using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ZuvoSign;

/// <summary>The hand written methods of the envelopes: files in, files out.</summary>
public sealed partial class EnvelopesResource
{
    /// <summary>
    /// Makes an envelope as a draft, or sends it at once with Send = true (POST /v1/envelopes). With files they go as
    /// multipart parts named "file" and the parameters as JSON in the part named "data"; without files, give
    /// Documents with FileName and ContentBase64.
    /// </summary>
    /// <param name="parameters">Title, recipients, fields, send and the rest.</param>
    /// <param name="files">Up to 10 files of 50 MB each.</param>
    /// <param name="options">Per request options: the Idempotency-Key, a timeout, the number of retries.</param>
    /// <param name="cancellationToken">Stops the request and any wait between retries.</param>
    /// <returns>The envelope.</returns>
    public Task<Envelope> CreateAsync(EnvelopesCreateParams parameters, IEnumerable<FileUpload>? files = null, RequestOptions? options = null, CancellationToken cancellationToken = default)
        => _client.SendJsonAsync(Operations.PostEnvelopes, "/v1/envelopes", null, JsonBody.From(parameters, ZuvoSignJson.Context.EnvelopesCreateParams), ZuvoSignJson.Context.Envelope, options, cancellationToken, files?.ToList());

    /// <summary>Adds one document to a draft, sent as a file (POST /v1/envelopes/{id}/documents).</summary>
    /// <param name="id">The envelope's id.</param>
    /// <param name="file">The file.</param>
    /// <param name="options">Per request options.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The envelope.</returns>
    public Task<Envelope> AddDocumentAsync(string id, FileUpload file, RequestOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (file is null)
        {
            throw new ZuvoSignConfigurationException("A file is required.", "invalid_file", "file");
        }

        return _client.SendJsonAsync(Operations.PostEnvelopesByIdDocuments, "/v1/envelopes/" + Paths.Segment("id", id) + "/documents", null, null, ZuvoSignJson.Context.Envelope, options, cancellationToken, new[] { file });
    }

    /// <summary>Adds one document to a draft, sent as base64 JSON (FileName and ContentBase64).</summary>
    /// <param name="id">The envelope's id.</param>
    /// <param name="parameters">The file's name and content.</param>
    /// <param name="options">Per request options.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The envelope.</returns>
    public Task<Envelope> AddDocumentAsync(string id, EnvelopesAddDocumentParams parameters, RequestOptions? options = null, CancellationToken cancellationToken = default)
        => _client.SendJsonAsync(Operations.PostEnvelopesByIdDocuments, "/v1/envelopes/" + Paths.Segment("id", id) + "/documents", null, JsonBody.From(parameters, ZuvoSignJson.Context.EnvelopesAddDocumentParams), ZuvoSignJson.Context.Envelope, options, cancellationToken);

    /// <summary>Replaces every field of a draft (PUT /v1/envelopes/{id}/fields).</summary>
    /// <param name="id">The envelope's id.</param>
    /// <param name="fields">The fields, by position or by anchor text.</param>
    /// <param name="options">Per request options.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The envelope.</returns>
    public Task<Envelope> SetFieldsAsync(string id, IEnumerable<EnvelopesSetFieldsParamsField> fields, RequestOptions? options = null, CancellationToken cancellationToken = default)
        => SetFieldsAsync(id, new EnvelopesSetFieldsParams { Fields = fields?.ToList() }, options, cancellationToken);

    /// <summary>
    /// Downloads a file of the envelope (GET /v1/envelopes/{id}/download): File = "signed" (the default), "original",
    /// "audit_trail" or "zip"; Document = the document's index. Dispose the result when done.
    /// <code>
    /// await using var signed = await client.Envelopes.DownloadAsync(id);
    /// await signed.SaveToAsync("signed.pdf");
    /// </code>
    /// </summary>
    /// <param name="id">The envelope's id.</param>
    /// <param name="parameters">Which file, and which document.</param>
    /// <param name="options">Per request options.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The file as a stream, with its name and type.</returns>
    public Task<DownloadedFile> DownloadAsync(string id, EnvelopesDownloadParams? parameters = null, RequestOptions? options = null, CancellationToken cancellationToken = default)
        => _client.SendFileAsync(Operations.GetEnvelopesByIdDownload, "/v1/envelopes/" + Paths.Segment("id", id) + "/download", parameters?.ToQuery(), options, cancellationToken);
}

/// <summary>The hand written method of the events feed.</summary>
public sealed partial class EventsResource
{
    /// <summary>
    /// Events after the sequence number After, oldest first (GET /v1/events). While the feed is not open for your
    /// account this throws a ZuvoSignInvalidRequestException with the code events_feed_off (webhooks still deliver every event).
    /// </summary>
    /// <param name="parameters">After, Type and Limit.</param>
    /// <param name="options">Per request options.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>One page: Data, HasMore and NextAfter.</returns>
    public async Task<EventsListResponse> ListAsync(EventsListParams? parameters = null, RequestOptions? options = null, CancellationToken cancellationToken = default)
    {
        try
        {
            return await _client.SendJsonAsync(Operations.GetEvents, "/v1/events", parameters?.ToQuery(), null, ZuvoSignJson.Context.EventsListResponse, options, cancellationToken).ConfigureAwait(false);
        }
        catch (ZuvoSignApiException e)
        {
            var mapped = Errors.EventsFeed(e);
            if (ReferenceEquals(mapped, e))
            {
                throw;
            }

            throw mapped;
        }
    }
}
