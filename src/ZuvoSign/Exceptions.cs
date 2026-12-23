using System;
using System.Collections.Generic;
using System.Text.Json;

namespace ZuvoSign;

// Every exception the library throws:
//
//   ZuvoSignException                        the base of all of them
//     ZuvoSignApiException                   the API answered with an error
//       ZuvoSignInvalidRequestException      400, 404, 409 (not idempotency), 413, 415, 422
//       ZuvoSignAuthenticationException      401
//       ZuvoSignPermissionDeniedException    403
//       ZuvoSignPlanLimitException           403 for a plan limit, and 402
//       ZuvoSignRateLimitException           429
//       ZuvoSignIdempotencyException         an Idempotency-Key problem
//       ZuvoSignServerException              5xx
//     ZuvoSignConnectionException            no answer at all
//       ZuvoSignTimeoutException             no answer in time
//     ZuvoSignSignatureVerificationException a webhook signature did not match
//     ZuvoSignConfigurationException         a wrong key, base URL or argument, found before any request
//
// A cancel by the caller's CancellationToken is an OperationCanceledException, never one of these.

/// <summary>The base of every exception this library throws.</summary>
public class ZuvoSignException : Exception
{
    private static readonly IReadOnlyDictionary<string, string> NoHeaders = new Dictionary<string, string>();

    /// <summary>Makes an exception with a default message.</summary>
    public ZuvoSignException()
        : this("ZuvoSign error.")
    {
    }

    /// <summary>Makes an exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public ZuvoSignException(string message)
        : base(message)
    {
        Headers = NoHeaders;
    }

    /// <summary>Makes an exception with a message and the exception that caused it.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public ZuvoSignException(string message, Exception? innerException)
        : base(message, innerException)
    {
        Headers = NoHeaders;
    }

    internal ZuvoSignException(string message, string? code, string? param, Exception? innerException)
        : base(message, innerException)
    {
        Code = code;
        Param = param;
        Headers = NoHeaders;
    }

    internal ZuvoSignException(ErrorInfo info)
        : base(info.Message)
    {
        Status = info.Status;
        Type = info.Type;
        Code = info.Code;
        Param = info.Param;
        RequestId = info.RequestId;
        DocUrl = info.DocUrl;
        RetryAfter = info.RetryAfter;
        Body = info.Body;
        BodyJson = info.BodyJson;
        Headers = info.Headers ?? NoHeaders;
    }

    /// <summary>The HTTP status of the answer, or null when there was no answer.</summary>
    public int? Status { get; }

    /// <summary>The API's error type (invalid_request_error, authentication_error and so on).</summary>
    public string? Type { get; }

    /// <summary>A stable code (see <see cref="ErrorCodes"/>); http_&lt;status&gt; when the answer was not the API's error shape.</summary>
    public string? Code { get; }

    /// <summary>The field the error is about, when there is one.</summary>
    public string? Param { get; }

    /// <summary>The request id (req_...), from the error body or the Request-Id header. Give it to support.</summary>
    public string? RequestId { get; }

    /// <summary>A page that explains the code.</summary>
    public string? DocUrl { get; }

    /// <summary>How long the API asked to wait (the Retry-After header), when it said.</summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>The answer's body as text (at most 2000 characters when it is not JSON).</summary>
    public string? Body { get; }

    /// <summary>The answer's body as JSON, when it is JSON.</summary>
    public JsonElement? BodyJson { get; }

    /// <summary>The answer's headers, names in lower case.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; }
}

/// <summary>The API answered, and the answer is an error. <see cref="ZuvoSignException.Status"/> and <see cref="ZuvoSignException.Code"/> say which.</summary>
public class ZuvoSignApiException : ZuvoSignException
{
    /// <summary>Makes an exception with a default message.</summary>
    public ZuvoSignApiException()
    {
    }

    /// <summary>Makes an exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public ZuvoSignApiException(string message)
        : base(message)
    {
    }

    /// <summary>Makes an exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public ZuvoSignApiException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    internal ZuvoSignApiException(ErrorInfo info)
        : base(info)
    {
    }
}

/// <summary>The request is wrong (400, 404, 409, 413, 415, 422). <see cref="ZuvoSignException.Param"/> names the field when there is one.</summary>
public class ZuvoSignInvalidRequestException : ZuvoSignApiException
{
    /// <summary>Makes an exception with a default message.</summary>
    public ZuvoSignInvalidRequestException()
    {
    }

    /// <summary>Makes an exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public ZuvoSignInvalidRequestException(string message)
        : base(message)
    {
    }

    /// <summary>Makes an exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public ZuvoSignInvalidRequestException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    internal ZuvoSignInvalidRequestException(ErrorInfo info)
        : base(info)
    {
    }
}

/// <summary>The key is missing, unknown, revoked or expired (401).</summary>
public class ZuvoSignAuthenticationException : ZuvoSignApiException
{
    /// <summary>Makes an exception with a default message.</summary>
    public ZuvoSignAuthenticationException()
    {
    }

    /// <summary>Makes an exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public ZuvoSignAuthenticationException(string message)
        : base(message)
    {
    }

    /// <summary>Makes an exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public ZuvoSignAuthenticationException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    internal ZuvoSignAuthenticationException(ErrorInfo info)
        : base(info)
    {
    }
}

/// <summary>The key or the account may not do this (403).</summary>
public class ZuvoSignPermissionDeniedException : ZuvoSignApiException
{
    /// <summary>Makes an exception with a default message.</summary>
    public ZuvoSignPermissionDeniedException()
    {
    }

    /// <summary>Makes an exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public ZuvoSignPermissionDeniedException(string message)
        : base(message)
    {
    }

    /// <summary>Makes an exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public ZuvoSignPermissionDeniedException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    internal ZuvoSignPermissionDeniedException(ErrorInfo info)
        : base(info)
    {
    }
}

/// <summary>A plan limit is reached, or the balance cannot pay (403 or 402).</summary>
public class ZuvoSignPlanLimitException : ZuvoSignApiException
{
    /// <summary>Makes an exception with a default message.</summary>
    public ZuvoSignPlanLimitException()
    {
    }

    /// <summary>Makes an exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public ZuvoSignPlanLimitException(string message)
        : base(message)
    {
    }

    /// <summary>Makes an exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public ZuvoSignPlanLimitException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    internal ZuvoSignPlanLimitException(ErrorInfo info)
        : base(info)
    {
    }
}

/// <summary>Too many requests (429). <see cref="ZuvoSignException.RetryAfter"/> holds the time to wait.</summary>
public class ZuvoSignRateLimitException : ZuvoSignApiException
{
    /// <summary>Makes an exception with a default message.</summary>
    public ZuvoSignRateLimitException()
    {
    }

    /// <summary>Makes an exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public ZuvoSignRateLimitException(string message)
        : base(message)
    {
    }

    /// <summary>Makes an exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public ZuvoSignRateLimitException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    internal ZuvoSignRateLimitException(ErrorInfo info)
        : base(info)
    {
    }
}

/// <summary>The Idempotency-Key is not valid, still in use, or was used with another request.</summary>
public class ZuvoSignIdempotencyException : ZuvoSignApiException
{
    /// <summary>Makes an exception with a default message.</summary>
    public ZuvoSignIdempotencyException()
    {
    }

    /// <summary>Makes an exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public ZuvoSignIdempotencyException(string message)
        : base(message)
    {
    }

    /// <summary>Makes an exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public ZuvoSignIdempotencyException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    internal ZuvoSignIdempotencyException(ErrorInfo info)
        : base(info)
    {
    }
}

/// <summary>A failure on the API's side (5xx). Trying again with the same Idempotency-Key is safe.</summary>
public class ZuvoSignServerException : ZuvoSignApiException
{
    /// <summary>Makes an exception with a default message.</summary>
    public ZuvoSignServerException()
    {
    }

    /// <summary>Makes an exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public ZuvoSignServerException(string message)
        : base(message)
    {
    }

    /// <summary>Makes an exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public ZuvoSignServerException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    internal ZuvoSignServerException(ErrorInfo info)
        : base(info)
    {
    }
}

/// <summary>The request got no answer (network down, DNS, connection refused or reset).</summary>
public class ZuvoSignConnectionException : ZuvoSignException
{
    /// <summary>Makes an exception with a default message.</summary>
    public ZuvoSignConnectionException()
    {
    }

    /// <summary>Makes an exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public ZuvoSignConnectionException(string message)
        : base(message)
    {
    }

    /// <summary>Makes an exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public ZuvoSignConnectionException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    internal ZuvoSignConnectionException(string message, string code, Exception? innerException)
        : base(message, code, null, innerException)
    {
    }
}

/// <summary>The request got no answer in time (the client's Timeout). A cancel by your own token is an OperationCanceledException instead.</summary>
public class ZuvoSignTimeoutException : ZuvoSignConnectionException
{
    /// <summary>Makes an exception with a default message.</summary>
    public ZuvoSignTimeoutException()
    {
    }

    /// <summary>Makes an exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public ZuvoSignTimeoutException(string message)
        : base(message)
    {
    }

    /// <summary>Makes an exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public ZuvoSignTimeoutException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    internal ZuvoSignTimeoutException(string message, string code, Exception? innerException)
        : base(message, code, innerException)
    {
    }
}

/// <summary>A webhook request's ZuvoSign-Signature header does not match its body, or is too old.</summary>
public class ZuvoSignSignatureVerificationException : ZuvoSignException
{
    /// <summary>Makes an exception with a default message.</summary>
    public ZuvoSignSignatureVerificationException()
    {
    }

    /// <summary>Makes an exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public ZuvoSignSignatureVerificationException(string message)
        : base(message)
    {
    }

    /// <summary>Makes an exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public ZuvoSignSignatureVerificationException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    internal ZuvoSignSignatureVerificationException(string message, string code)
        : base(message, code, null, null)
    {
    }
}

/// <summary>The client cannot make the request as asked: a wrong key, base URL or argument. Found before anything is sent.</summary>
public class ZuvoSignConfigurationException : ZuvoSignException
{
    /// <summary>Makes an exception with a default message.</summary>
    public ZuvoSignConfigurationException()
    {
    }

    /// <summary>Makes an exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public ZuvoSignConfigurationException(string message)
        : base(message)
    {
    }

    /// <summary>Makes an exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public ZuvoSignConfigurationException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    internal ZuvoSignConfigurationException(string message, string code, string? param = null, Exception? innerException = null)
        : base(message, code, param, innerException)
    {
    }
}
