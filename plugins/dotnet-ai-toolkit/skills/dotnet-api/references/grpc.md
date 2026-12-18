| Field | Value |
| --- | --- |
| name | grpc |
| description | Production gRPC services and clients for ASP.NET Core .NET 10: proto contract design, deadlines and cancellation propagation, interceptors, Status and rich error model, client factory, built-in retries, health checks, JSON transcoding, gRPC-Web, and in-memory tests. Use when calling another service synchronously over binary RPC. |
| version | 1.0.0 |
| language | C# 14 |
| framework | .NET 10 |
| dependencies | Grpc.AspNetCore, Grpc.Net.ClientFactory, Grpc.Tools, Grpc.AspNetCore.HealthChecks, Microsoft.AspNetCore.Grpc.JsonTranscoding, Microsoft.AspNetCore.Mvc.Testing (tests) |
| source | Microsoft Learn gRPC for .NET docs; grpc.io; community practitioner write-ups; paraphrased guidance |

# gRPC

## Overview

gRPC puts the contract in a `.proto` file and generates strongly typed server base classes and clients. It runs on HTTP/2 with protobuf binary payloads, so it is compact, fast, and supports streaming in both directions. In ASP.NET Core a gRPC service is a normal endpoint on Kestrel, so authentication, authorization, logging, health checks, and rate limiting still apply.

Use gRPC for internal service-to-service calls where typed contracts and low latency matter, and for streaming. Use REST for public APIs, browser clients, and partners. When you need both, JSON transcoding exposes a gRPC service as REST without a second implementation. See [rest-http-client](rest-http-client.md) for the REST side.

Boundaries: a gRPC service class is a transport adapter. Map the request to a command or query, call the handler, map the result back. Business rules stay in the application layer. See [mediatr](mediatr.md).

Versions: .NET 10 uses `Grpc.AspNetCore` 2.7x and `Grpc.Net.ClientFactory`. JSON transcoding ships as `Microsoft.AspNetCore.Grpc.JsonTranscoding` (it replaced the experimental gRPC HTTP API package). Transcoding supports unary and server streaming only.

## Quick Reference

| Concern | Pattern | Notes |
| --- | --- | --- |
| Contract | Versioned `.proto` in a shared contracts project | Package `orders.v1`; never reuse field numbers |
| Server | `AddGrpc()` + `MapGrpcService<T>()` | Requires HTTP/2; Kestrel negotiates it over TLS |
| Client | `AddGrpcClient<T>()` | Factory manages channel and handler lifetime |
| Deadlines | `deadline:` on every call | There is no default deadline |
| Propagation | `.EnableCallContextPropagation()` | Forwards deadline and cancellation to child calls |
| Errors | `RpcException` with a `StatusCode` | Rich details via `Google.Rpc.Status` |
| Cross-cutting | `Interceptor` subclasses | Registration order is execution order |
| Retries | `ServiceConfig` `RetryPolicy` on the channel | Only `Unavailable` by default; bounded by deadline |
| Health | `AddGrpcHealthChecks()` + `MapGrpcHealthChecksService()` | Standard `grpc.health.v1` protocol |
| REST bridge | `AddGrpc().AddJsonTranscoding()` | Unary and server streaming only |
| Browser | `UseGrpcWeb()` + `EnableGrpcWeb()` | Unary and server streaming only |

## Structure

```
src/
├── Orders.Contracts/
│   └── Protos/
│       └── orders/v1/orders.proto        // shared; Server in service, Client in callers
├── Orders.Api/
│   ├── Features/Orders/V1/
│   │   └── OrderGrpcService.cs           // transport adapter
│   ├── Grpc/
│   │   ├── ExceptionMappingInterceptor.cs
│   │   └── GrpcErrors.cs                 // rich error helpers
│   └── Program.cs
└── Billing.Api/
    └── Clients/
        └── OrdersClientRegistration.cs   // AddGrpcClient + retry config
tests/
└── Orders.Api.Tests/
    └── OrderGrpcServiceTests.cs
```

## Template: Contract Design

Version the package, reserve removed fields, start enums with an unspecified zero value, and use well-known types for time and optionality.

```proto
syntax = "proto3";

package orders.v1;

import "google/protobuf/timestamp.proto";

option csharp_namespace = "Orders.Contracts.V1";

service OrderService {
  rpc GetOrder (GetOrderRequest) returns (OrderReply);
  rpc CreateOrder (CreateOrderRequest) returns (OrderReply);
  rpc WatchOrders (WatchOrdersRequest) returns (stream OrderReply);
}

message GetOrderRequest { string id = 1; }

message CreateOrderRequest {
  string customer_id = 1;
  repeated OrderLine lines = 2;
  optional string note = 3;      // optional gives presence tracking
}

message OrderLine { string product_id = 1; int32 quantity = 2; }

message WatchOrdersRequest { string customer_id = 1; }

message OrderReply {
  reserved 4;                    // removed field; number must never be reused
  reserved "legacy_total";
  string id = 1;
  OrderStatus status = 2;
  google.protobuf.Timestamp created_at = 3;
}

enum OrderStatus {
  ORDER_STATUS_UNSPECIFIED = 0;  // zero value is the default on the wire
  ORDER_STATUS_PENDING = 1;
  ORDER_STATUS_CONFIRMED = 2;
  ORDER_STATUS_CANCELLED = 3;
}
```

The service project compiles the contract for the server, callers compile it for the client:

```xml
<!-- Orders.Api.csproj -->
<ItemGroup>
  <PackageReference Include="Grpc.AspNetCore" />
  <Protobuf Include="..\Orders.Contracts\Protos\orders\v1\orders.proto" GrpcServices="Server" />
</ItemGroup>

<!-- Billing.Api.csproj -->
<ItemGroup>
  <PackageReference Include="Google.Protobuf" />
  <PackageReference Include="Grpc.Net.ClientFactory" />
  <PackageReference Include="Grpc.Tools" PrivateAssets="All" />
  <Protobuf Include="..\Orders.Contracts\Protos\orders\v1\orders.proto" GrpcServices="Client" />
</ItemGroup>
```

## Template: Server Service

```csharp
// Features/Orders/V1/OrderGrpcService.cs
public sealed class OrderGrpcService(ISender sender, ILogger<OrderGrpcService> logger)
    : OrderService.OrderServiceBase
{
    public override async Task<OrderReply> GetOrder(GetOrderRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.Id, out var id))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Order id must be a GUID."));
        }

        var order = await sender.Send(new GetOrderQuery(id), context.CancellationToken)
            ?? throw new RpcException(new Status(StatusCode.NotFound, $"Order {id} was not found."));

        return order.ToReply();
    }

    public override async Task WatchOrders(
        WatchOrdersRequest request,
        IServerStreamWriter<OrderReply> responseStream,
        ServerCallContext context)
    {
        await foreach (var order in sender.CreateStream(new WatchOrdersQuery(request.CustomerId), context.CancellationToken))
        {
            await responseStream.WriteAsync(order.ToReply(), context.CancellationToken);
        }
    }
}
```

## Template: Server Registration

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddGrpc(options =>
{
    // Registration order is execution order: logging outermost, exception mapping inside it.
    options.Interceptors.Add<RequestLoggingInterceptor>();
    options.Interceptors.Add<ExceptionMappingInterceptor>();
    options.EnableDetailedErrors = builder.Environment.IsDevelopment();
    options.MaxReceiveMessageSize = 1 * 1024 * 1024;
})
.AddJsonTranscoding();

builder.Services.AddGrpcHealthChecks()
    .AddCheck("self", () => HealthCheckResult.Healthy());

var app = builder.Build();

app.UseGrpcWeb(new GrpcWebOptions { DefaultEnabled = false });

app.MapGrpcService<OrderGrpcService>().EnableGrpcWeb();
app.MapGrpcHealthChecksService();

if (app.Environment.IsDevelopment())
{
    app.MapGrpcReflectionService();
}

app.Run();

public partial class Program { }
```

Kestrel must offer HTTP/2. Over TLS this is automatic. Behind a TLS-terminating proxy that talks cleartext to the pod, configure an endpoint with `HttpProtocols.Http2`, and a separate HTTP/1.1 endpoint for REST or health probes if needed, because cleartext cannot negotiate protocols.

## Template: Error Model and Exception Mapping

gRPC errors are an `RpcException` carrying a `Status` (code plus detail string). Pick the code that describes the caller's remedy: `InvalidArgument` (fix the request), `NotFound`, `AlreadyExists`, `FailedPrecondition` (state conflict), `PermissionDenied`, `Unauthenticated`, `ResourceExhausted` (rate limited), `Unavailable` (transient, retry), `DeadlineExceeded`, `Internal`.

An interceptor turns domain exceptions into statuses once, so services stay clean and nothing leaks stack traces.

```csharp
// Grpc/ExceptionMappingInterceptor.cs
public sealed class ExceptionMappingInterceptor(ILogger<ExceptionMappingInterceptor> logger) : Interceptor
{
    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request,
        ServerCallContext context,
        UnaryServerMethod<TRequest, TResponse> continuation)
    {
        try
        {
            return await continuation(request, context);
        }
        catch (Exception ex) when (ex is not RpcException)
        {
            throw Map(ex, context);
        }
    }

    // Streaming handlers need their own override; unhandled call types bypass the interceptor.
    public override async Task ServerStreamingServerHandler<TRequest, TResponse>(
        TRequest request,
        IServerStreamWriter<TResponse> responseStream,
        ServerCallContext context,
        ServerStreamingServerMethod<TRequest, TResponse> continuation)
    {
        try
        {
            await continuation(request, responseStream, context);
        }
        catch (Exception ex) when (ex is not RpcException)
        {
            throw Map(ex, context);
        }
    }

    private RpcException Map(Exception ex, ServerCallContext context)
    {
        switch (ex)
        {
            case OrderNotFoundException:
                return new RpcException(new Status(StatusCode.NotFound, ex.Message));
            case ValidationException vex:
                return GrpcErrors.InvalidArgument(vex);
            case OperationCanceledException:
                return new RpcException(new Status(StatusCode.Cancelled, "The call was cancelled."));
            default:
                logger.LogError(ex, "Unhandled exception in {Method}", context.Method);
                var traceId = context.GetHttpContext().TraceIdentifier;
                return new RpcException(new Status(StatusCode.Internal, $"Internal error. Trace: {traceId}"));
        }
    }
}
```

For field-level validation, attach structured details with `Google.Rpc.Status` instead of packing text into the message. This is the gRPC equivalent of RFC 9457 problem details. See [problem-details](problem-details.md) for the HTTP side.

```csharp
// Grpc/GrpcErrors.cs  (packages: Grpc.StatusProto, Google.Api.CommonProtos)
public static class GrpcErrors
{
    public static RpcException InvalidArgument(ValidationException exception)
    {
        var badRequest = new BadRequest();
        foreach (var error in exception.Errors)
        {
            badRequest.FieldViolations.Add(new BadRequest.Types.FieldViolation
            {
                Field = error.PropertyName,
                Description = error.ErrorMessage,
            });
        }

        var status = new Google.Rpc.Status
        {
            Code = (int)Code.InvalidArgument,
            Message = "Request validation failed.",
            Details = { Any.Pack(badRequest) },
        };

        return status.ToRpcException();
    }
}

// Client side: read the details back
catch (RpcException ex) when (ex.GetRpcStatus() is { } status)
{
    var violations = status.GetDetail<BadRequest>()?.FieldViolations;
}
```

## Template: Client Factory, Deadlines, Retries

Register clients with the factory. It reuses `HttpClient` handlers and channels correctly and integrates DI, logging, and interceptors. Creating a `GrpcChannel` per call wastes connections and TLS handshakes.

```csharp
// Billing.Api/Clients/OrdersClientRegistration.cs
public static class OrdersClientRegistration
{
    public static IServiceCollection AddOrdersGrpcClient(this IServiceCollection services, IConfiguration config)
    {
        services
            .AddGrpcClient<OrderService.OrderServiceClient>(options =>
            {
                options.Address = new Uri(config["Services:Orders"]!);
            })
            .ConfigureChannel(channel =>
            {
                channel.ServiceConfig = new ServiceConfig
                {
                    MethodConfigs =
                    {
                        new MethodConfig
                        {
                            Names = { MethodName.Default },
                            RetryPolicy = new RetryPolicy
                            {
                                MaxAttempts = 4,
                                InitialBackoff = TimeSpan.FromMilliseconds(100),
                                MaxBackoff = TimeSpan.FromSeconds(1),
                                BackoffMultiplier = 2,
                                RetryableStatusCodes = { StatusCode.Unavailable },
                            },
                        },
                    },
                };
            })
            .AddInterceptor<ClientCorrelationInterceptor>()
            .EnableCallContextPropagation();

        return services;
    }
}
```

Calling with an explicit deadline (always UTC):

```csharp
public sealed class BillingService(OrderService.OrderServiceClient orders)
{
    public async Task<OrderReply> LoadOrderAsync(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            return await orders.GetOrderAsync(
                new GetOrderRequest { Id = id.ToString() },
                deadline: DateTime.UtcNow.AddSeconds(3),
                cancellationToken: cancellationToken);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.DeadlineExceeded)
        {
            throw new TimeoutException("Orders service did not answer in time.", ex);
        }
    }
}
```

Retry rules that bite in production:

- A call is retried only while the status is in `RetryableStatusCodes`, attempts remain, the deadline has not passed, and the call is not committed. A call commits once response headers arrive or the outgoing message exceeds the retry buffer.
- The deadline is one absolute point in time shared by all attempts. Retries do not extend it, so size the deadline for the full budget.
- Only retry idempotent calls. A retried `CreateOrder` without an idempotency key can create two orders.
- Do not stack the built-in gRPC retry and `AddStandardResilienceHandler()` on the same client. Their retries multiply. Pick one layer.
- The server must throw `RpcException` for failures. Returning a normal reply with an error flag looks like success to the client and never retries.
- `EnableCallContextPropagation()` throws if the client is used outside a gRPC or HTTP request, such as in a background service. Use `SuppressContextNotFoundErrors = true` there, or pass a deadline manually.

## Template: JSON Transcoding and gRPC-Web

Transcoding annotates RPCs with HTTP rules so one implementation serves gRPC and REST.

```proto
import "google/api/annotations.proto";

service OrderService {
  rpc GetOrder (GetOrderRequest) returns (OrderReply) {
    option (google.api.http) = { get: "/v1/orders/{id}" };
  }
  rpc CreateOrder (CreateOrderRequest) returns (OrderReply) {
    option (google.api.http) = { post: "/v1/orders" body: "*" };
  }
}
```

Add `Microsoft.AspNetCore.Grpc.JsonTranscoding` and call `AddGrpc().AddJsonTranscoding()` as shown above. Add `Microsoft.AspNetCore.Grpc.Swagger` if you want OpenAPI documents for the transcoded routes. Streaming limits: only server streaming works, delivered as line-delimited JSON.

gRPC-Web lets browsers call gRPC through HTTP/1.1 with the `Grpc.AspNetCore.Web` package. Enable it per service with `EnableGrpcWeb()` (or `DefaultEnabled = true`). Clients use `Grpc.Net.Client.Web` and its `GrpcWebHandler`. It supports unary and server streaming only, so prefer transcoding when the browser team wants plain `fetch`.

## Template: Health Checks and Interceptor Logging

```csharp
public sealed class RequestLoggingInterceptor(ILogger<RequestLoggingInterceptor> logger) : Interceptor
{
    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request,
        ServerCallContext context,
        UnaryServerMethod<TRequest, TResponse> continuation)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            return await continuation(request, context);
        }
        finally
        {
            logger.LogInformation(
                "gRPC {Method} finished in {ElapsedMs:F1} ms",
                context.Method,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }
}
```

Map health checks per service name if probes should target one service: `AddGrpcHealthChecks(o => o.Services.MapService("orders.v1.OrderService", r => r.Tags.Contains("orders")))`. Kubernetes can probe with the native gRPC probe on the pod.

## Testing

In-memory tests with `WebApplicationFactory<Program>` exercise the real pipeline, interceptors included, without opening a port.

```csharp
public sealed class OrderGrpcServiceTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    private OrderService.OrderServiceClient CreateClient(Action<IServiceCollection>? configure = null)
    {
        var customized = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => configure?.Invoke(services)));

        var channel = GrpcChannel.ForAddress(
            customized.Server.BaseAddress,
            new GrpcChannelOptions { HttpHandler = customized.Server.CreateHandler() });

        return new OrderService.OrderServiceClient(channel);
    }

    [Fact]
    public async Task GetOrder_returns_not_found_status_for_unknown_id()
    {
        var client = CreateClient(s => s.AddSingleton<IOrderReader, EmptyOrderReader>());

        var ex = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetOrderAsync(new GetOrderRequest { Id = Guid.NewGuid().ToString() }));

        Assert.Equal(StatusCode.NotFound, ex.StatusCode);
    }

    [Fact]
    public async Task GetOrder_returns_invalid_argument_for_malformed_id()
    {
        var client = CreateClient();

        var ex = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetOrderAsync(new GetOrderRequest { Id = "not-a-guid" }));

        Assert.Equal(StatusCode.InvalidArgument, ex.StatusCode);
    }

    [Fact]
    public async Task GetOrder_exceeds_deadline_when_handler_is_slow()
    {
        var client = CreateClient(s => s.AddSingleton<IOrderReader, SlowOrderReader>());

        var ex = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetOrderAsync(
                new GetOrderRequest { Id = Guid.NewGuid().ToString() },
                deadline: DateTime.UtcNow.AddMilliseconds(100)));

        Assert.Equal(StatusCode.DeadlineExceeded, ex.StatusCode);
    }
}

file sealed class EmptyOrderReader : IOrderReader
{
    public Task<OrderDto?> FindAsync(Guid id, CancellationToken ct) => Task.FromResult<OrderDto?>(null);
}

file sealed class SlowOrderReader : IOrderReader
{
    public async Task<OrderDto?> FindAsync(Guid id, CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(5), ct);
        return null;
    }
}
```

For more on hosting, see [integration-testing](../../dotnet-testing/references/integration-testing.md).

## Critical Rules

1. Set a deadline on every unary client call. gRPC has no default, so a stuck server holds the caller indefinitely.
2. Pass `context.CancellationToken` into every async dependency. A cancelled call does not stop code that ignores the token.
3. Use `AddGrpcClient<T>()` and `.EnableCallContextPropagation()`. Manual channels leak connections and drop deadlines in call chains.
4. Throw `RpcException` with a precise `StatusCode`. Plain exceptions become `Unknown` and are not retried or mapped.
5. Never reuse or renumber proto fields. Mark removed fields `reserved`. Old clients still send the old numbers.
6. Give enums an `UNSPECIFIED = 0` value. Zero is the default and must mean "not set".
7. Retry only `Unavailable` and only idempotent methods. Retrying writes without an idempotency key duplicates side effects.
8. Use one retry layer per client. Stacking gRPC retries and an HTTP resilience handler multiplies attempts.
9. Hide internals from clients. Return a trace id, log the exception, and keep `EnableDetailedErrors` for development only.
10. Keep service classes thin. Transport mapping only; rules live in handlers so they are reusable and testable.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: No deadline, the call can hang forever
await client.GetOrderAsync(request);

// ✅ CORRECT: Explicit UTC deadline plus caller cancellation
await client.GetOrderAsync(request, deadline: DateTime.UtcNow.AddSeconds(3), cancellationToken: ct);

// ❌ WRONG: Server ignores client cancellation
public override async Task<OrderReply> GetOrder(GetOrderRequest request, ServerCallContext context)
    => (await orders.GetAsync(Guid.Parse(request.Id))).ToReply();

// ✅ CORRECT: Flow the call token downstream
public override async Task<OrderReply> GetOrder(GetOrderRequest request, ServerCallContext context)
    => (await orders.GetAsync(Guid.Parse(request.Id), context.CancellationToken)).ToReply();

// ❌ WRONG: New channel per call
using var channel = GrpcChannel.ForAddress(url);
var client = new OrderService.OrderServiceClient(channel);

// ✅ CORRECT: Client from the factory, registered once
builder.Services.AddGrpcClient<OrderService.OrderServiceClient>(o => o.Address = new Uri(url));

// ❌ WRONG: Error encoded in a successful reply, clients never retry or see a failure status
return new OrderReply { Id = "", Status = OrderStatus.Unspecified };

// ✅ CORRECT: Failure signalled with a status code
throw new RpcException(new Status(StatusCode.NotFound, "Order not found."));

// ❌ WRONG: Raw exception text and stack trace sent to the client
throw new RpcException(new Status(StatusCode.Internal, ex.ToString()));

// ✅ CORRECT: Generic message with a trace id, details logged
logger.LogError(ex, "Unhandled in {Method}", context.Method);
throw new RpcException(new Status(StatusCode.Internal, $"Internal error. Trace: {traceId}"));

// ❌ WRONG: Two retry layers on one client (3 x 4 attempts)
services.AddGrpcClient<OrderService.OrderServiceClient>(o => o.Address = uri)
    .ConfigureChannel(c => c.ServiceConfig = retryConfig)
    .AddStandardResilienceHandler();

// ✅ CORRECT: One retry layer, built-in gRPC retries
services.AddGrpcClient<OrderService.OrderServiceClient>(o => o.Address = uri)
    .ConfigureChannel(c => c.ServiceConfig = retryConfig);

// ❌ WRONG: Reusing a proto field number after deleting a field
message OrderReply { string id = 1; string status_text = 4; }

// ✅ CORRECT: Reserve the removed number and name
message OrderReply { reserved 4; reserved "legacy_total"; string id = 1; }

// ❌ WRONG: Streaming method not covered by the interceptor
public override Task<TResponse> UnaryServerHandler<TRequest, TResponse>(/* ... */) { /* only unary */ }

// ✅ CORRECT: Override each call type the interceptor must wrap
public override Task ServerStreamingServerHandler<TRequest, TResponse>(/* ... */) { /* wrap */ }
```

---

## Agent Gotchas

1. Agents write `new GrpcChannel` in handlers. Use `AddGrpcClient<T>()`.
2. Agents pass `DateTime.Now` as the deadline. The deadline must be UTC or it fires early or late.
3. Agents add Polly `AddPolicyHandler` retries to a gRPC client and expect them to catch `RpcException` from the transport. Use the channel `ServiceConfig` retry policy instead.
4. Agents add only `UnaryServerHandler` to an interceptor, then wonder why streaming calls are unlogged. Override each handler type.
5. Agents forget the HTTP/2 requirement and run cleartext behind a proxy on a shared HTTP/1.1 port. Configure `HttpProtocols.Http2` on the gRPC endpoint.
6. Agents set `Guid` or `decimal` fields as proto types that do not exist. Use `string` for GUIDs and a money message or integer minor units for decimals.
7. Agents enable `EnableCallContextPropagation()` on clients used from a `BackgroundService`, which throws. Suppress the error or pass explicit deadlines.
8. Agents expect JSON transcoding to support client streaming or bidirectional streaming. Only unary and server streaming work.

## Prerequisites

- .NET 10 SDK, `Grpc.AspNetCore`, `Grpc.Net.ClientFactory`, `Grpc.Tools`
- A shared contracts project or package for `.proto` files
- HTTP/2 capable ingress or load balancer between services (gRPC needs L7-aware balancing; plain L4 pins all calls to one pod)

## Knowledge Sources

This skill paraphrases the following. It does not copy their text.

- Microsoft Learn, "Reliable gRPC services with deadlines and cancellation", "Transient fault handling with gRPC retries", "gRPC client factory integration in .NET", "gRPC JSON transcoding in ASP.NET Core gRPC apps", "gRPC health checks in ASP.NET Core", "Error handling with gRPC on .NET" (ASP.NET Core 10 docs)
- Mert Ozen, "gRPC in Production: Interceptors, Authentication, Load Balancing, Retries and Health Checks" (mertozen.com), source of the stacked-retry multiplication warning
- Coding Droplets, "gRPC Client Resilience in ASP.NET Core: Retries, Timeouts, and Circuit Breakers" (codingdroplets.com)
- 7Tech, "gRPC Deadline Propagation Runbook" (7tech.co.in), no-default-deadline and propagation guidance
- OneUptime, "How to Create Custom gRPC Interceptors in .NET" (oneuptime.com)

## Related Skills

- [rest-http-client](rest-http-client.md) - REST alternative and resilience handler
- [versioning](versioning.md) - Contract versioning
- [problem-details](problem-details.md) - Mapping errors for HTTP callers
- [authentication](authentication.md) - Bearer tokens on gRPC calls
- [mediatr](mediatr.md) - Handlers behind the service
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - In-memory hosting

## References

- [gRPC services with ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/grpc/)
- [Deadlines and cancellation](https://learn.microsoft.com/en-us/aspnet/core/grpc/deadlines-cancellation)
- [Retries](https://learn.microsoft.com/en-us/aspnet/core/grpc/retries)
- [Client factory](https://learn.microsoft.com/en-us/aspnet/core/grpc/clientfactory)
- [JSON transcoding](https://learn.microsoft.com/en-us/aspnet/core/grpc/json-transcoding)
- [Health checks](https://learn.microsoft.com/en-us/aspnet/core/grpc/health-checks)
- [grpc.io status codes](https://grpc.io/docs/guides/status-codes/)
