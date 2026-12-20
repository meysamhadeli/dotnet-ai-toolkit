---
type: 'llm'
weight: 2
---

PASS if the fixed method is `async Task<string>`, accepts a `CancellationToken` parameter, passes it to `GetStringAsync(url, cancellationToken)`, awaits instead of using `.Result` or `.Wait()`, and uses `ConfigureAwait(false)` or explains why context capture is avoided. FAIL if the method still returns `string`, blocks on `.Result` or `.Wait()`, uses `async void`, or omits cancellation.
