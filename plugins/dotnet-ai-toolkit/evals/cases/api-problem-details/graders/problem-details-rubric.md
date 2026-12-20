---
type: 'llm'
weight: 2
---

PASS if the answer registers `AddProblemDetails()`, implements `IExceptionHandler` and registers it with `AddExceptionHandler`, uses `UseExceptionHandler()` or `IProblemDetailsService` to map domain exceptions to client statuses such as 404 and 409, and returns RFC 7807 problem details for expected failures. FAIL if it hand-writes JSON error middleware, catches every exception in a custom middleware, or leaves unhandled exceptions as empty 500 responses.
