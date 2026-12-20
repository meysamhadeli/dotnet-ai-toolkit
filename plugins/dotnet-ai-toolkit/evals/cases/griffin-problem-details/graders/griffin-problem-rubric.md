---
type: 'llm'
weight: 2
---

PASS if the answer registers `AddProblemDetails()` and calls `UseCustomProblemDetails()`, and tells handlers to throw Griffin exceptions that map to the right statuses: `NotFoundException` 404, `ConflictException` 409, `ValidationException` 400, `BadRequestException` 400. It must warn that `DomainException` and `AggregateNotFoundException` are not mapped to client statuses (they become 500). FAIL if it writes custom exception middleware or an `IExceptionHandler` from scratch, relies on `UseCustomProblemDetails` without `AddProblemDetails()`, or maps `DomainException` to 409 or 404.
