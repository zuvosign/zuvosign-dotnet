# Changelog

## 0.1.0 (23 Dec 2026)

- First release of the .NET client, made from the API's OpenAPI document (2026-12-17).
- Every `/v1` route as a typed async method: envelopes, recipients, templates, verify, events, webhook endpoints,
  test mode, usage, team, contacts and brand, plus `RequestAsync` for any route.
- Every method takes a `RequestOptions` and a `CancellationToken`. `ListAllAsync` and the other `...AllAsync`
  methods walk every page as an `IAsyncEnumerable`.
- Retries on network errors, timeouts, 429 and 5xx with Retry-After (seconds or a date), backoff and jitter; one
  Idempotency-Key per write, kept for every retry.
- Files from a path, a stream or bytes, streamed as multipart. Downloads come back as a stream with `SaveToAsync`.
- Exceptions by kind: `ZuvoSignInvalidRequestException`, `ZuvoSignAuthenticationException`,
  `ZuvoSignPermissionDeniedException`, `ZuvoSignPlanLimitException`, `ZuvoSignRateLimitException`,
  `ZuvoSignIdempotencyException`, `ZuvoSignServerException`, `ZuvoSignConnectionException`,
  `ZuvoSignTimeoutException`.
- `ZuvoSignWebhooks.Verify()` and `Sign()`, with more than one secret while a secret rolls, and a typed class per event.
- While the events feed is not open for an account, `Events.ListAsync` throws a `ZuvoSignInvalidRequestException`
  with the code `events_feed_off` and a plain message, instead of a bare 404.
- `ZuvoSign.Extensions.DependencyInjection`: `services.AddZuvoSign()` with IHttpClientFactory.
- .NET 10, .NET 11 and .NET Standard 2.0 (for .NET Framework 4.6.2 and later). Trimming and native AOT friendly on
  .NET 10 and 11.
