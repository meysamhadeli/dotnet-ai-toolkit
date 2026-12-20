---
type: 'llm'
weight: 2
---

PASS if the answer uses `AddRateLimiter` with a partitioned limiter (`RateLimitPartition.GetFixedWindowLimiter` via `AddPolicy`, or `PartitionedRateLimiter.Create`) keyed by the client IP, applies `UseRateLimiter`, configures a 5-requests-per-minute window, sets `RejectionStatusCode` to 429 and includes a `Retry-After` header (for example via `OnRejected`), and configures `UseForwardedHeaders` (ForwardedHeadersOptions) before rate limiting because nginx terminates the connection. FAIL if it uses a single global limiter, reads `X-Forwarded-For` without forwarded-header configuration, or omits 429 or Retry-After.
