---
name: dotnet-devops
description: Build, containerize, orchestrate, and run modern .NET (10+) services with CI/CD pipelines, Docker, Kubernetes, and .NET Aspire. Use when setting up pipelines, images, cluster manifests, or local multi-service orchestration.
user-invocable: true
---

# dotnet-devops

Routes build and deployment requests to the matching reference file. Load only the file that fits the task.

## Routing

| Topic | Reference | Use when |
| --- | --- | --- |
| CI/CD | [references/ci-cd.md](references/ci-cd.md) | Build, test, and publish pipelines |
| Docker | [references/docker.md](references/docker.md) | Container images for services |
| Kubernetes | [references/kubernetes.md](references/kubernetes.md) | Deployments, probes, security context, services, autoscaling, and disruption budgets |
| Helm | [references/helm.md](references/helm.md) | Chart packaging, per-environment values, and safe installs and upgrades |
| Aspire | [references/aspire.md](references/aspire.md) | Local and test orchestration of services and dependencies with the AppHost |
| Observability | [references/observability.md](references/observability.md) | OpenTelemetry Collector, Grafana Tempo, Loki, Prometheus, and Grafana wiring |
| YARP | [references/yarp.md](references/yarp.md) | API gateway routes, clusters, load balancing, and health checks with YARP |

## Version-Aware Workflow

For version-sensitive work, follow the shared [version-aware workflow](../../version-awareness.md). It covers project version detection, API verification, reference metadata, and the version notes for this skill.

## Scope

In scope: building, containerizing, packaging, deploying, and running .NET services, including the CI/CD pipeline, container images, Kubernetes manifests, Helm charts, Aspire orchestration, the YARP API gateway deployment and configuration, and the observability backend stack (Collector, Tempo, Loki, Prometheus, Grafana).
Out of scope: application instrumentation code (see dotnet-api), test strategy and test code (see dotnet-testing), API design and data access (see dotnet-api), and language practice (see dotnet-csharp).
