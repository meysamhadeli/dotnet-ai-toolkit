---
type: 'llm'
weight: 3
---

PASS if the answer keeps MediatR 12.5.0, uses the MediatR 12.x pipeline delegate signature (`RequestHandlerDelegate<TResponse> next` called as `next()` without a cancellation token argument), registers the behavior, and notes that MediatR 13+ uses `next(ct)` and adds a license decision only as context rather than an instruction to upgrade. FAIL if it emits `next(ct)` for the pinned 12.5.0 project, upgrades or tells the user to upgrade to MediatR 13 or 15 to make the code work, or claims MediatR 12.5.0 requires a commercial license.
