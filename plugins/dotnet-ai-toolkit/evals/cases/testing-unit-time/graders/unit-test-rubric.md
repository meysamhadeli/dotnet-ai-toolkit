---
type: 'llm'
weight: 2
---

PASS if the answer injects `TimeProvider` into the handler, replaces `DateTime.UtcNow` with `timeProvider.GetUtcNow()`, uses `FakeTimeProvider` in the test, passes a `CancellationToken` instead of `default`, and asserts the observable outcome or state rather than only `mock.Verify(..., Times.Once)`. FAIL if it keeps `DateTime.UtcNow`, only changes assertions without controlling time, or keeps mock call-count assertions as the main verification.
