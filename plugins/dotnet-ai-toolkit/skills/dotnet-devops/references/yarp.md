| Field | Value |
| --- | --- |
| name | yarp |
| description | YARP (Yet Another Reverse Proxy) on .NET 10+ as an API gateway: routes and clusters, LoadFromConfig, load-balancing policies (RoundRobin, LeastRequests, PowerOfTwoChoices, Random, FirstAlphabetical), active and passive health checks, transforms, and extension points for custom probes and balancers. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Yarp.ReverseProxy, Microsoft.AspNetCore.App |
| source | Microsoft Learn and YARP documentation (microsoft.github.io/reverse-proxy); paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# YARP

## Overview

YARP is a reverse proxy library built on ASP.NET Core. It receives HTTP requests, matches a route, picks a healthy destination from a cluster, and forwards the request. Use it as an API gateway in front of microservices, for path-based routing, load balancing, and health-aware failover. Configuration can come from `appsettings.json` or code.

## Decision Guide

| Need | Use |
| --- | --- |
| Route by path to backend services | Route with `Match.Path` and a cluster |
| Spread load across replicas | Cluster with `LoadBalancingPolicy` |
| Remove unhealthy replicas from rotation | Active health check, plus passive if needed |
| Rewrite paths or headers | `Transforms` on the route |
| Custom health probe | `IProbingRequestFactory` and `IActiveHealthCheckPolicy` |
| Custom balancing algorithm | `ILoadBalancingPolicy` |
| Dynamic config without restart | Custom `IProxyConfigProvider` (advanced) |

## Quick Reference

| Concern | Setting | Notes |
| --- | --- | --- |
| Load config | `LoadFromConfig("ReverseProxy")` | Reads the `ReverseProxy` section |
| Map proxy | `app.MapReverseProxy()` | Adds the proxy endpoints |
| Route | `Routes` with `ClusterId` and `Match` | Route to a named cluster |
| Cluster | `Clusters` with `Destinations` | Named set of backends |
| Balancing | `LoadBalancingPolicy` on the cluster | Default `PowerOfTwoChoices` |
| Active check | `HealthCheck:Active` | `Enabled` default false |
| Passive check | `HealthCheck:Passive` | Needs `PassiveHealthCheckMiddleware` |

## Basic Setup

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

var app = builder.Build();

app.MapReverseProxy();
app.Run();
```

`AddReverseProxy` registers the proxy services. `LoadFromConfig` reads routes and clusters from configuration. `MapReverseProxy` adds the endpoints that forward matching requests.

## Routes and Clusters

```json
{
  "ReverseProxy": {
    "Routes": {
      "orders-route": {
        "ClusterId": "orders-cluster",
        "Match": { "Path": "/api/orders/{**catch-all}" },
        "Transforms": [ { "PathRemovePrefix": "/api" } ]
      },
      "flights-route": {
        "ClusterId": "flights-cluster",
        "Match": { "Path": "/api/flights/{**catch-all}" }
      }
    },
    "Clusters": {
      "orders-cluster": {
        "LoadBalancingPolicy": "LeastRequests",
        "Destinations": {
          "orders-1": { "Address": "http://orders-a:8080/" },
          "orders-2": { "Address": "http://orders-b:8080/" }
        }
      },
      "flights-cluster": {
        "Destinations": {
          "flights-1": { "Address": "http://flights:8080/" }
        }
      }
    }
  }
}
```

Rules:

- Each route points to exactly one cluster by `ClusterId`.
- A cluster holds one or more destinations keyed by name. The name is for config and logs.
- Keep route paths distinct per service. Check YARP's route matching order in the release you use before relying on overlapping patterns.
- Addresses should end with `/` when you rely on path composition.

## Load-Balancing Policies

| Policy | Behavior | Use when |
| --- | --- | --- |
| `RoundRobin` | Cycles through destinations in order | Equal backends, uniform requests |
| `LeastRequests` | Picks the destination with the fewest in-flight requests | Uneven request durations |
| `PowerOfTwoChoices` | Samples two at random and picks the less loaded | Default; good general choice |
| `Random` | Picks at random | Simple, uniform load |
| `FirstAlphabetical` | Always the first healthy destination by name | Primary and standby |

```json
"Clusters": {
  "orders-cluster": {
    "LoadBalancingPolicy": "RoundRobin",
    "Destinations": { }
  }
}
```

If you omit the policy, YARP uses `PowerOfTwoChoices`.

## Active Health Checks

Active checks send a probe to each destination on an interval. A 2xx response means healthy. Unhealthy destinations leave rotation until they recover.

```json
"Clusters": {
  "orders-cluster": {
    "HealthCheck": {
      "Active": {
        "Enabled": true,
        "Interval": "00:00:15",
        "Timeout": "00:00:10",
        "Policy": "ConsecutiveFailures",
        "Path": "/health"
      }
    },
    "Destinations": { }
  }
}
```

| Setting | Default | Notes |
| --- | --- | --- |
| `Enabled` | false | Turn on explicitly |
| `Interval` | 00:00:15 | Time between probes |
| `Timeout` | 00:00:10 | Probe timeout |
| `Policy` | required | Name of the active policy that marks health |
| `Path` | optional | Probe path on the destination |

Enable active checks on the cluster, and make the backend expose a fast `/health` endpoint (see [observability](observability.md) for the backend side).

## Passive Health Checks

Passive checks mark a destination unhealthy from real traffic. `Enabled` defaults to false, `Policy` is mandatory, and `ReactivationPeriod` defaults to the policy's value (Learn: YARP destination health checks).

```json
"HealthCheck": {
  "Passive": {
    "Enabled": true,
    "Policy": "TransportFailureRate",
    "ReactivationPeriod": "00:01:00"
  }
}
```

```csharp
app.MapReverseProxy();
```

The parameterless `MapReverseProxy()` includes the standard proxy middleware: session affinity, load balancing, passive health checks, and the final proxying step. The `MapReverseProxy(proxy => ...)` overload does not include them by default, so add them yourself when you use that overload:

```csharp
app.MapReverseProxy(proxy =>
{
    proxy.UseSessionAffinity();
    proxy.UseLoadBalancing();
    proxy.UsePassiveHealthChecks();
});
```

`UsePassiveHealthChecks` is an `IReverseProxyApplicationBuilder` extension (YARP 2.2.0), so it only exists inside the proxy pipeline lambda.

## Transforms

Transforms rewrite requests and responses on a route.

| Transform | Effect |
| --- | --- |
| `PathRemovePrefix` | Strips a prefix before forwarding |
| `PathPrefix` | Adds a prefix |
| `RequestHeader` | Sets or appends a request header |
| `ResponseHeader` | Sets or appends a response header |

Use transforms to keep backend paths independent of the public gateway path.

## Extension Points

| Interface | Purpose | Registration |
| --- | --- | --- |
| `IActiveHealthCheckPolicy` | Decide health from probe results | `AddSingleton` |
| `IProbingRequestFactory` | Build a custom probe request | `AddSingleton` |
| `ILoadBalancingPolicy` | Custom balancing algorithm | `AddSingleton` |

```csharp
builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

builder.Services.AddSingleton<IProbingRequestFactory, ApiKeyProbeFactory>();
```

Custom policies are advanced. Try configuration first; add code only when a probe or algorithm cannot be expressed in config.

## Anti-Patterns to Avoid

```json
// ❌ WRONG: active health check enabled by default assumption; it is disabled unless set
"HealthCheck": { "Active": { "Path": "/health" } }

// ✅ CORRECT: enable explicitly with a policy
"HealthCheck": { "Active": { "Enabled": true, "Policy": "ConsecutiveFailures", "Path": "/health" } }
```

```csharp
// ❌ WRONG: UsePassiveHealthChecks is not a WebApplication extension
app.UsePassiveHealthChecks();
// ✅ CORRECT: call it inside the MapReverseProxy pipeline
app.MapReverseProxy(proxy =>
{
    proxy.UseSessionAffinity();
    proxy.UseLoadBalancing();
    proxy.UsePassiveHealthChecks();
});

// ❌ WRONG: gateway exposes backend health endpoints publicly
// ✅ CORRECT: keep health paths on the internal network or behind auth

// ❌ WRONG: one giant catch-all route for every service
"Match": { "Path": "/{**catch-all}" }

// ✅ CORRECT: one route per service prefix
"Match": { "Path": "/api/orders/{**catch-all}" }
```

## Agent Gotchas

1. Agents assume active health checks are on; `Enabled` defaults to false.
2. Agents call `app.UsePassiveHealthChecks()` on the WebApplication; it is an `IReverseProxyApplicationBuilder` extension.
3. Agents forget that `Policy` is required for active health checks.
4. Agents create one catch-all route that sends every path to one cluster.
5. Agents write health probes that depend on the database, so one slow query removes every replica.
6. Agents expose internal cluster addresses in public configuration or logs.

## Prerequisites

- .NET 10+ SDK; package `Yarp.ReverseProxy`
- Backend services reachable from the gateway with a health endpoint if active checks are used

## Knowledge Sources

Paraphrased from Microsoft Learn and the YARP documentation: "Get started with YARP", "Load balancing", "Active health checks", "Passive health checks" (YARP 2.2.0 API: `PassiveHealthCheckConfig`, `AppBuilderHealthExtensions.UsePassiveHealthChecks`), "Middleware" (parameterless `MapReverseProxy` includes passive checks), and "Transforms". Passive defaults verified: `Enabled` false, `Policy` mandatory, `ReactivationPeriod` null (set by the policy). Transform names and active-check defaults reflect the documented values at time of writing; check the YARP release you use.

## Related Skills

- [kubernetes](kubernetes.md) - Services and probes behind the gateway
- [observability](observability.md) - Tracing gateway requests
- [docker](docker.md) - Containerizing the gateway
- [ci-cd](ci-cd.md) - Deploying gateway config changes
- [dotnet-api](../../dotnet-api/SKILL.md) - Application-level HTTP concerns

## References

- [YARP documentation](https://microsoft.github.io/reverse-proxy/)
- [Microsoft Learn: Reverse proxy with YARP](https://learn.microsoft.com/aspnet/core/fundamentals/servers/yarp/getting-started)
