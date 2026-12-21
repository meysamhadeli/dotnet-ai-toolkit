| Field | Value |
| --- | --- |
| name | observability |
| description | Observability backend stack for .NET 10+ services: OpenTelemetry Collector (receivers, processors, memory_limiter, tail_sampling, k8sattributes, spanmetrics, agent vs gateway), Grafana Tempo, Loki, Prometheus, and Grafana provisioning with log-trace-metric correlation, RED metrics, SLO burn-rate alerts, security, sizing, and validation. |
| language | YAML, C# 14+, Bash |
| framework | .NET 10+ |
| dependencies | OpenTelemetry Collector (contrib), Grafana Tempo, Grafana Loki, Prometheus, Grafana, Docker Compose, Kubernetes or Helm (optional), telemetrygen |
| source | OpenTelemetry Collector documentation and component READMEs; Grafana Tempo, Loki, and Grafana documentation; Prometheus OpenTelemetry guide; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Observability Backend Stack

## Overview

Instrumented .NET services emit traces, metrics, and logs over OTLP. Something has to receive, protect, enrich, sample, route, and store that data, and something has to let people query it. The standard open-source answer is one **OpenTelemetry Collector** in front of three stores (**Tempo** for traces, **Loki** for logs, **Prometheus** for metrics) with **Grafana** as the single UI. Services know one endpoint; backends can change without redeploying applications.

```mermaid
flowchart LR
    A[.NET services] -->|OTLP| C[Collector]
    C --> T[Tempo]
    C -->|/otlp| L[Loki]
    C --> P[Prometheus]
    T -->|span metrics| P
    G[Grafana] --> T & L & P
```

This reference covers the **backend** side. Producing telemetry in the application is in [open-telemetry](../../dotnet-api/references/open-telemetry.md) and [logging](../../dotnet-api/references/logging.md).

### Benefits

✅ One OTLP endpoint for apps; swapping a backend is a Collector change, not a code change
✅ Central redaction, sampling, filtering, and cardinality control
✅ Correlation: log to trace, trace to logs, metric exemplar to trace
✅ Config as code: Compose locally, Helm or the Operator in Kubernetes

### What this stack is not for

| Not here | Why | Use instead |
| --- | --- | --- |
| Choosing spans and meters in code | Application concern | [open-telemetry](../../dotnet-api/references/open-telemetry.md) |
| Writing log messages, in-code redaction | Application concern | [logging](../../dotnet-api/references/logging.md) |
| Durable business audit trail | Telemetry is sampled and expires | Audit tables in the database |
| Local dev with zero setup | Five containers is heavy | The Aspire dashboard, see [aspire](aspire.md) |
| Long-term metrics at large scale | Single Prometheus is bounded by local disk | Mimir, Thanos, or a managed service |

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| Local development, one host | Compose stack below (single Collector) | Same config shape as production |
| Quick local look only | Aspire dashboard | No backends to run |
| Kubernetes, few services | Collector as one `Deployment` (gateway) | Simple; scale later |
| Keep all errors and slow traces, drop most others | Tail sampling in a gateway | Decision needs the whole trace |
| Only cut volume cheaply | Head sampling in the SDK | No Collector memory cost, but blind to outcome |
| Several gateway replicas with tail sampling | Agent `loadbalancing` exporter by trace ID | All spans of a trace must reach one replica |
| RED metrics from spans | `spanmetrics` connector **or** Tempo metrics-generator | Both together double-count |
| .NET metrics | OTLP push to Prometheus | No scrape endpoint in the app |
| Beyond one node | Object storage (S3, GCS, Azure) for Tempo and Loki | Local disk is dev-grade |

## Quick Reference

| Component | Role | Ports | Config file |
| --- | --- | --- | --- |
| OTel Collector | Receive, process, export | 4317 gRPC, 4318 HTTP, 13133 health, 8888 own metrics | `otel-collector-config.yaml` |
| Tempo | Trace storage and query | 3200 API, 4317 OTLP gRPC | `tempo.yaml` |
| Loki | Log storage and query | 3100 (OTLP at `/otlp`) | `loki-config.yaml` |
| Prometheus | Metrics, rules, exemplars | 9090 | `prometheus.yml`, `rules/*.yml` |
| Grafana | UI, alerting, dashboards | 3000 | `provisioning/**` |

App-side variables (`OTEL_EXPORTER_OTLP_ENDPOINT`, `_PROTOCOL`, `OTEL_SERVICE_NAME`, `OTEL_RESOURCE_ATTRIBUTES`, `OTEL_TRACES_SAMPLER`) are shown in the .NET wiring section.

## Structure

```
deployments/
├── docker-compose.observability.yaml
├── .env.example                         # image tags and secrets as placeholders
├── otel-collector-config.yaml
├── tempo.yaml
├── loki-config.yaml
├── prometheus.yml
├── rules/
│   ├── recording.yml                    # RED recording rules
│   └── alerts.yml                       # SLO burn-rate alerts
├── grafana/provisioning/
│   ├── datasources/datasources.yaml
│   ├── dashboards/dashboards.yaml       # provider pointing at the JSON folder
│   ├── dashboards-json/red.json
│   └── alerting/alerting.yaml           # contact points, policies
└── k8s/otel-values.yaml                 # Helm values (or an Operator CR)
```

## Templates

### Compose stack

Image tags live in `.env`; replace each placeholder with a current tag (verify on each project's release page). `${VAR:?msg}` makes Compose fail fast instead of pulling something unexpected.

```yaml
# docker-compose.observability.yaml
name: observability

services:
  otel-collector:
    image: otel/opentelemetry-collector-contrib:${OTELCOL_TAG:?set OTELCOL_TAG}
    command: ["--config=/etc/otelcol/config.yaml"]
    restart: unless-stopped
    volumes:
      - ./otel-collector-config.yaml:/etc/otelcol/config.yaml:ro
    environment:
      DEPLOY_ENV: ${DEPLOY_ENV:-dev}
    ports: ["4317:4317", "4318:4318", "13133:13133"]
    depends_on: [tempo, loki, prometheus]
    deploy: { resources: { limits: { memory: 512M } } }

  tempo:
    image: grafana/tempo:${TEMPO_TAG:?set TEMPO_TAG}
    command: ["-config.file=/etc/tempo/tempo.yaml"]
    restart: unless-stopped
    volumes:
      - ./tempo.yaml:/etc/tempo/tempo.yaml:ro
      - tempo-data:/var/tempo
    # No published ports: only the Collector and Grafana reach it.

  loki:
    image: grafana/loki:${LOKI_TAG:?set LOKI_TAG}
    command: ["-config.file=/etc/loki/loki.yaml"]
    restart: unless-stopped
    volumes:
      - ./loki-config.yaml:/etc/loki/loki.yaml:ro
      - loki-data:/loki

  prometheus:
    image: prom/prometheus:${PROMETHEUS_TAG:?set PROMETHEUS_TAG}
    restart: unless-stopped
    command:
      - --config.file=/etc/prometheus/prometheus.yml
      - --storage.tsdb.path=/prometheus
      - --storage.tsdb.retention.time=15d
      - --web.enable-otlp-receiver            # OTLP metrics at /api/v1/otlp/v1/metrics
      - --web.enable-remote-write-receiver    # Tempo metrics-generator pushes here
      - --enable-feature=exemplar-storage     # keep exemplars (trace_id on histogram buckets)
    volumes:
      - ./prometheus.yml:/etc/prometheus/prometheus.yml:ro
      - ./rules:/etc/prometheus/rules:ro
      - prometheus-data:/prometheus

  grafana:
    image: grafana/grafana:${GRAFANA_TAG:?set GRAFANA_TAG}
    restart: unless-stopped
    environment:
      GF_SECURITY_ADMIN_PASSWORD__FILE: /run/secrets/grafana_admin_password
      GF_AUTH_ANONYMOUS_ENABLED: "false"
      GF_USERS_ALLOW_SIGN_UP: "false"
      SLACK_WEBHOOK_URL: ${SLACK_WEBHOOK_URL:-}
    secrets: [grafana_admin_password]
    volumes:
      - ./grafana/provisioning:/etc/grafana/provisioning:ro
      - grafana-data:/var/lib/grafana
    ports: ["127.0.0.1:3000:3000"]   # loopback only; front with a TLS reverse proxy
    depends_on: [tempo, loki, prometheus]

secrets:
  grafana_admin_password:
    file: ./secrets/grafana_admin_password.txt   # not committed

volumes: { tempo-data: {}, loki-data: {}, prometheus-data: {}, grafana-data: {} }
```

```bash
# .env.example  (replace every <verify-...> with a real, current tag)
OTELCOL_TAG=<verify-collector-contrib-tag>
TEMPO_TAG=<verify-tempo-tag>
LOKI_TAG=<verify-loki-3.x-tag>
PROMETHEUS_TAG=<verify-prometheus-3.x-tag>
GRAFANA_TAG=<verify-grafana-tag>
```

The Collector image has no shell, so a Compose `healthcheck` cannot exec into it. Probe `http://localhost:13133` from the host or another container.

### Collector configuration

Processor **order is execution order**: `memory_limiter` first, `batch` last. Every component must also be listed in `service` to be enabled. The two-pipeline trace layout computes span metrics **before** sampling, so RED numbers reflect all traffic, then samples what reaches Tempo.

```yaml
# otel-collector-config.yaml
extensions:
  health_check:
    endpoint: 0.0.0.0:13133
  zpages:
    endpoint: 127.0.0.1:55679        # debug UI; never expose publicly

receivers:
  otlp:
    protocols:
      grpc:
        endpoint: 0.0.0.0:4317       # inside a container the default (localhost) is unreachable
      http:
        endpoint: 0.0.0.0:4318

processors:
  memory_limiter:
    check_interval: 1s
    limit_mib: 400                   # about 80% of a 512 MiB container limit
    spike_limit_mib: 100             # about 20-25% of limit_mib
  resource/env:
    attributes:
      - key: deployment.environment.name
        value: ${env:DEPLOY_ENV}
        action: upsert
  attributes/scrub:
    actions:
      - key: http.request.header.authorization
        action: delete
      - key: user.email
        action: hash
  filter/noise:
    error_mode: ignore
    traces:
      span:
        - 'attributes["url.path"] == "/health" or attributes["url.path"] == "/alive"'
    logs:
      log_record:
        - 'IsMatch(body, ".*GET /health.*")'
  tail_sampling:
    decision_wait: 10s
    num_traces: 50000
    expected_new_traces_per_sec: 200
    policies:
      - { name: keep-errors, type: status_code, status_code: { status_codes: [ERROR] } }
      - { name: keep-slow, type: latency, latency: { threshold_ms: 1000 } }
      - { name: sample-rest, type: probabilistic, probabilistic: { sampling_percentage: 10 } }
  batch:
    send_batch_size: 8192
    timeout: 5s

connectors:
  forward/sampling: {}               # hands spans from the ingest pipeline to the sampling pipeline
  spanmetrics:
    histogram:
      explicit:
        buckets: [10ms, 50ms, 100ms, 250ms, 500ms, 1s, 2.5s, 5s]
    dimensions:
      - name: http.request.method
      - name: http.response.status_code
    exemplars:
      enabled: true

exporters:
  otlp/tempo:
    endpoint: tempo:4317
    tls: { insecure: true }          # dev only; use mTLS or a private network in production
  otlphttp/loki:
    endpoint: http://loki:3100/otlp
  otlphttp/prometheus:
    endpoint: http://prometheus:9090/api/v1/otlp   # exporter appends /v1/metrics
  debug:
    verbosity: basic

service:
  extensions: [health_check, zpages]
  telemetry:
    metrics:
      readers:
        - pull:
            exporter:
              prometheus: { host: 0.0.0.0, port: 8888 }
  pipelines:
    traces/ingest:
      receivers: [otlp]
      processors: [memory_limiter, resource/env, attributes/scrub, filter/noise]
      exporters: [spanmetrics, forward/sampling]
    traces/sampled:
      receivers: [forward/sampling]
      processors: [tail_sampling, batch]
      exporters: [otlp/tempo]
    metrics:
      receivers: [otlp, spanmetrics]
      processors: [memory_limiter, resource/env, batch]
      exporters: [otlphttp/prometheus]
    logs:
      receivers: [otlp]
      processors: [memory_limiter, resource/env, attributes/scrub, filter/noise, batch]
      exporters: [otlphttp/loki]
```

- `tail_sampling`, `k8sattributes`, `loadbalancing`, and `spanmetrics` live in the **contrib** distribution; the core `otelcol` build lacks several. Confirm with `otelcol components`. The `forward` connector is core.
- Use `${env:NAME}` for substitution; never paste secrets into YAML.
- Span metrics computed after tail sampling are biased low, which is why `spanmetrics` sits before it. For the SLO below prefer the .NET `http.server.request.duration` metric from the app (exact, unsampled).

### Agent and gateway layout

An **agent** runs next to the workload (sidecar or DaemonSet): local buffering plus host and pod metadata. A **gateway** is a central `Deployment`: owns sampling, filtering, redaction, and backend credentials. Tail sampling needs every span of a trace on one gateway replica, so agents use the `loadbalancing` exporter keyed by trace ID.

```yaml
# agent: forward traces to gateway replicas by trace ID
exporters:
  loadbalancing:
    routing_key: traceID
    protocol:
      otlp:
        tls: { insecure: true }
    resolver:
      dns:
        hostname: otel-gateway-headless.observability.svc.cluster.local
        port: 4317
processors:
  k8sattributes:
    auth_type: serviceAccount
    passthrough: false
    extract:
      metadata: [k8s.namespace.name, k8s.pod.name, k8s.deployment.name, k8s.node.name]
    pod_association:
      - sources: [{ from: resource_attribute, name: k8s.pod.ip }]
      - sources: [{ from: connection }]
```

`k8sattributes` needs RBAC: `get`, `list`, `watch` on `pods`, `namespaces`, `nodes`, and on `replicasets` in `apps`. Without it the processor silently adds nothing; look for forbidden errors in the Collector log.

| Topology | Strengths | Costs |
| --- | --- | --- |
| Gateway only | One component; central policy | No host context |
| Agent plus gateway | Enrichment at source, central sampling | Two tiers; trace-ID balancing |

### Tempo configuration

Single binary, local storage, metrics-generator pushing span metrics and service graphs to Prometheus. This is the **Tempo 2.x** shape. Tempo 3.0 removes the `ingester`, `ingester_client`, `compactor`, and `metrics_generator_client` blocks and the `local_blocks` processor; compaction moves to `backend_scheduler` and `backend_worker`, and the live-store handles block building (verified in the Grafana 3.0 migration guide). Use `tempo-cli migrate config --mode=monolithic old.yaml > new.yaml` to convert. Whether 3.0 rejects unknown fields at startup is unverified. If you pin 3.x, migrate this file and confirm where retention is configured.

```yaml
# tempo.yaml  (Tempo 2.x monolithic)
stream_over_http_enabled: true
usage_report:
  reporting_enabled: false

server:
  http_listen_port: 3200
  log_level: info

distributor:
  receivers:
    otlp:
      protocols:
        grpc:
          endpoint: 0.0.0.0:4317

ingester:
  max_block_duration: 5m

compactor:
  compaction:
    block_retention: 336h            # 14 days of traces

metrics_generator:
  registry:
    external_labels:
      source: tempo
  storage:
    path: /var/tempo/generator/wal
    remote_write:
      - url: http://prometheus:9090/api/v1/write
        send_exemplars: true

storage:
  trace:
    backend: local                   # dev only; use s3, gcs, or azure in production
    wal:
      path: /var/tempo/wal
    local:
      path: /var/tempo/blocks

overrides:
  defaults:
    metrics_generator:
      processors: [service-graphs, span-metrics]
```

For production replace `backend: local` with `backend: s3` (or `gcs`, `azure`) plus a `s3:` block (`bucket`, `endpoint`, `access_key`, `secret_key`); take credentials from the environment (`-config.expand-env=true`) or workload identity, never from the file.

Choose **either** Tempo's metrics-generator **or** the Collector `spanmetrics` connector; running both double-counts. If you keep the connector, drop `span-metrics` from `processors`. TraceQL metrics additionally need the `local-blocks` processor in 2.x (verify flags for your version).

TraceQL starters:

```
{ resource.service.name = "orders-api" && status = error }
{ span.http.route = "/orders/{id}" && duration > 500ms }
```

### Loki configuration

Loki ingests OTLP at `/otlp` over HTTP, so use the Collector `otlphttp` exporter. Structured metadata must be enabled (the default in Loki 3.x, but state it). A short default list of resource attributes (for example `service.name`, `k8s.namespace.name`, `k8s.pod.name`, `deployment.environment.name`, `cloud.region`) become **index labels**; everything else, including `trace_id` and `span_id`, is stored as **structured metadata**.

```yaml
# loki-config.yaml (single binary, filesystem)
auth_enabled: false                  # single tenant; enable and send X-Scope-OrgID for multi-tenant

server:
  http_listen_port: 3100

common:
  instance_addr: 127.0.0.1
  path_prefix: /loki
  replication_factor: 1
  ring:
    kvstore:
      store: inmemory
  storage:
    filesystem:
      chunks_directory: /loki/chunks
      rules_directory: /loki/rules

schema_config:
  configs:
    - from: 2024-04-01
      store: tsdb
      object_store: filesystem       # use s3, gcs, or azure in production
      schema: v13
      index:
        prefix: index_
        period: 24h

limits_config:
  allow_structured_metadata: true
  retention_period: 336h             # 14 days; needs the compactor below
  volume_enabled: true

compactor:
  working_directory: /loki/compactor
  retention_enabled: true
  delete_request_store: filesystem

analytics:
  reporting_enabled: false
```

To change storage or schema later, **add** a new `schema_config` entry with a future `from` date; never edit an existing one, because Loki uses `from` to read old data.

LogQL starters (dots in attribute names become underscores; structured metadata is filtered after the stream selector, so `trace_id` is not a selector):

```
{service_name="orders-api"} | detected_level="error"
{service_name="orders-api"} |= "timeout" | trace_id != ""
sum by (service_name) (rate({deployment_environment_name="prod"} | detected_level="error" [5m]))
```

### Prometheus configuration

```yaml
# prometheus.yml
global:
  scrape_interval: 15s
  evaluation_interval: 15s

otlp:
  promote_resource_attributes:       # resource attributes that become metric labels
    - service.name
    - service.namespace
    - service.instance.id
    - service.version
    - deployment.environment.name
    - k8s.namespace.name

storage:
  exemplars:
    max_exemplars: 100000

rule_files:
  - /etc/prometheus/rules/*.yml

scrape_configs:
  - { job_name: otel-collector, static_configs: [{ targets: ["otel-collector:8888"] }] }
  - { job_name: tempo, static_configs: [{ targets: ["tempo:3200"] }] }
```

| Path | How | Use when |
| --- | --- | --- |
| OTLP push | Collector `otlphttp` to `/api/v1/otlp`; needs `--web.enable-otlp-receiver` | Default for .NET metrics |
| Remote write | `--web.enable-remote-write-receiver` | Tempo metrics-generator; Prometheus-format senders |
| Scrape | `scrape_configs` | Exporters and the Collector's own `:8888` |

Both receivers are off by default because Prometheus has no built-in authentication; keep them on a private network or behind an authenticating proxy. OTLP names are translated per the receiver's `translation_strategy` (default escapes dots to underscores and adds unit and type suffixes), so query `http_server_request_duration_seconds_bucket`, not `http.server.request.duration`.

```yaml
# rules/recording.yml  (RED from the .NET http.server.request.duration metric)
groups:
  - name: red
    interval: 30s
    rules:
      - record: service:http_requests:rate5m
        expr: sum by (service_name) (rate(http_server_request_duration_seconds_count[5m]))
      - record: service:http_errors:ratio_rate5m
        expr: |
          sum by (service_name) (rate(http_server_request_duration_seconds_count{http_response_status_code=~"5.."}[5m]))
          / sum by (service_name) (rate(http_server_request_duration_seconds_count[5m]))
      - record: service:http_latency_seconds:p95_5m
        expr: histogram_quantile(0.95, sum by (service_name, le) (rate(http_server_request_duration_seconds_bucket[5m])))
```

### SLO and burn-rate alerts

For a 99.9% availability SLO the error budget is 0.1%. Page on a fast burn (14.4x over one hour, confirmed by a 5-minute window), ticket on a slow burn (6x over six hours, confirmed by 30 minutes). Pairing a long and a short window avoids paging on an incident that already ended.

```yaml
# rules/alerts.yml
groups:
  - name: slo-availability
    rules:
      - record: service:http_errors:ratio_rate30m
        expr: |
          sum by (service_name) (rate(http_server_request_duration_seconds_count{http_response_status_code=~"5.."}[30m]))
          / sum by (service_name) (rate(http_server_request_duration_seconds_count[30m]))
      - record: service:http_errors:ratio_rate1h
        expr: |
          sum by (service_name) (rate(http_server_request_duration_seconds_count{http_response_status_code=~"5.."}[1h]))
          / sum by (service_name) (rate(http_server_request_duration_seconds_count[1h]))
      - record: service:http_errors:ratio_rate6h
        expr: |
          sum by (service_name) (rate(http_server_request_duration_seconds_count{http_response_status_code=~"5.."}[6h]))
          / sum by (service_name) (rate(http_server_request_duration_seconds_count[6h]))
      - alert: ErrorBudgetFastBurn
        expr: service:http_errors:ratio_rate1h > (14.4 * 0.001) and service:http_errors:ratio_rate5m > (14.4 * 0.001)
        for: 2m
        labels: { severity: page }
        annotations:
          summary: "{{ $labels.service_name }} is burning error budget 14x faster than allowed"
      - alert: ErrorBudgetSlowBurn
        expr: service:http_errors:ratio_rate6h > (6 * 0.001) and service:http_errors:ratio_rate30m > (6 * 0.001)
        for: 15m
        labels: { severity: ticket }
        annotations:
          summary: "{{ $labels.service_name }} is slowly consuming its error budget"
```

`ratio_rate5m` comes from `recording.yml`; each series name is defined once. Prometheus evaluates rules; delivery needs Alertmanager or Grafana-managed alerting (contact points below).

### Grafana provisioning

Stable `uid` values let datasources and dashboards reference each other.

```yaml
# grafana/provisioning/datasources/datasources.yaml
apiVersion: 1

datasources:
  - name: Prometheus
    type: prometheus
    uid: prometheus
    access: proxy
    url: http://prometheus:9090
    isDefault: true
    editable: false
    jsonData:
      httpMethod: POST
      exemplarTraceIdDestinations:           # metric exemplar -> trace
        - name: trace_id
          datasourceUid: tempo

  - name: Tempo
    type: tempo
    uid: tempo
    access: proxy
    url: http://tempo:3200
    editable: false
    jsonData:
      serviceMap:
        datasourceUid: prometheus
      nodeGraph:
        enabled: true
      streamingEnabled:
        search: true
      tracesToLogsV2:                        # span -> logs
        datasourceUid: loki
        spanStartTimeShift: -5m
        spanEndTimeShift: 5m
        filterByTraceID: true
        filterBySpanID: false
      tracesToMetrics:                       # span -> metrics
        datasourceUid: prometheus
        queries:
          - name: Request rate
            query: sum(rate(http_server_request_duration_seconds_count{$$__tags}[5m]))
        tags:
          - { key: service.name, value: service_name }

  - name: Loki
    type: loki
    uid: loki
    access: proxy
    url: http://loki:3100
    editable: false
    jsonData:
      derivedFields:                         # log -> trace
        - name: TraceID
          datasourceUid: tempo
          matcherType: label                 # match a field or structured-metadata name (verify in your Grafana)
          matcherRegex: trace_id
          url: "$${__value.raw}"
```

If your Grafana lacks `matcherType: label`, use a regex over the log line, for example `matcherRegex: '"trace_id":"(\w+)"'` (the capture group is the ID), which works when the body or JSON contains it.

A `file` dashboard provider (`apiVersion: 1`, `providers: [{ name: red, type: file, allowUiUpdates: false, options: { path: /etc/grafana/provisioning/dashboards-json, foldersFromFilesStructure: true } }]`) in `dashboards/dashboards.yaml` loads the JSON files.

Put dashboard JSON files in `dashboards-json/`. A RED dashboard is three time-series panels over the recording rules (`service:http_requests:rate5m`, `service:http_errors:ratio_rate5m`, `service:http_latency_seconds:p95_5m`) with a `service` variable from `label_values(http_server_request_duration_seconds_count, service_name)`; set `"exemplar": true` on the latency target to show trace links. Build it in the UI, export the JSON, and commit it.

```yaml
# grafana/provisioning/alerting/alerting.yaml
apiVersion: 1
contactPoints:
  - orgId: 1
    name: oncall-slack
    receivers:
      - uid: oncall-slack
        type: slack
        settings:
          url: ${SLACK_WEBHOOK_URL}
policies:
  - orgId: 1
    receiver: oncall-slack
    group_by: [alertname, service_name]
    routes:
      - receiver: oncall-slack
        object_matchers:
          - [severity, "=", page]
```

Grafana-managed alert rules use a verbose query-and-expression model. Keep rules in Prometheus files (reviewable, testable with `promtool`) or build the rule in the UI and export it to provisioning YAML.

### .NET application wiring

Environment variables keep the app backend-agnostic:

```yaml
orders-api:
  environment:
    OTEL_SERVICE_NAME: orders-api
    OTEL_RESOURCE_ATTRIBUTES: service.version=1.4.2,deployment.environment.name=dev
    OTEL_EXPORTER_OTLP_ENDPOINT: http://otel-collector:4317
    OTEL_EXPORTER_OTLP_PROTOCOL: grpc
    OTEL_TRACES_SAMPLER: parentbased_always_on      # Collector tail sampling decides
    OTEL_METRICS_EXEMPLAR_FILTER: trace_based       # verify support in your SDK version
    OTEL_EXPORTER_OTLP_HEADERS: ${OTEL_AUTH_HEADER:-}   # Authorization=Bearer <token>, from a secret
```

```csharp
builder.Logging.AddOpenTelemetry(o => { o.IncludeScopes = true; o.IncludeFormattedMessage = true; });

builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService(builder.Environment.ApplicationName))
    .WithTracing(t => t.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation())
    .WithMetrics(m => m.AddAspNetCoreInstrumentation().AddRuntimeInstrumentation())
    .UseOtlpExporter();   // reads OTEL_EXPORTER_OTLP_* from configuration
```

With `http/protobuf`, the SDK appends `/v1/traces`, `/v1/metrics`, `/v1/logs` to `OTEL_EXPORTER_OTLP_ENDPOINT` when it is set through the environment; if you set `Endpoint` in code per signal you must include the full path. `UseOtlpExporter()` cannot be combined with signal-specific `AddOtlpExporter()` on the same builder.

### Kubernetes: Helm or Operator

Values for the `open-telemetry/opentelemetry-collector` chart (contrib image, gateway mode). Value names follow the chart's documented shape; verify against the chart version you install.

```yaml
# k8s/otel-values.yaml
mode: deployment
replicaCount: 2
image: { repository: otel/opentelemetry-collector-contrib, tag: "<verify-collector-tag>" }
presets:
  kubernetesAttributes: { enabled: true }   # adds the k8sattributes processor and RBAC
resources:
  requests: { cpu: 200m, memory: 512Mi }
  limits:   { cpu: "1",  memory: 1Gi }
config:
  processors:
    memory_limiter: { check_interval: 1s, limit_mib: 800, spike_limit_mib: 200 }
```

The **OpenTelemetry Operator** is the alternative: an `OpenTelemetryCollector` resource (`apiVersion: opentelemetry.io/v1beta1`) with `spec.mode` (`deployment`, `daemonset`, `sidecar`, `statefulset`), `spec.image`, and the same Collector config under `spec.config`. It can also inject auto-instrumentation, rarely needed when the app already uses the SDK. Backends normally use the Grafana-maintained charts (Tempo, Loki, Grafana) and the `prometheus-community` chart, each with object storage and persistent volumes. See [helm](helm.md) for chart and values conventions and [kubernetes](kubernetes.md) for probes, limits, network policies, and secrets.

### Security

- **Grafana**: anonymous access off, sign-up off, admin password from a file or secret (`__FILE` suffix), loopback or private bind, TLS at a reverse proxy, SSO for people.
- **Collector ingest**: terminate TLS on the receiver and add an auth extension (for example `bearertokenauth`) when senders are outside the trusted network.
- **Backends**: never publish Tempo, Loki, or Prometheus ports to the internet; their write APIs are unauthenticated by default. Use network policies, a private network, or an authenticating proxy.
- **Secrets**: `${env:...}` or Kubernetes Secrets; nothing secret in committed YAML or images.
- **Data hygiene**: drop or hash sensitive attributes in the Collector (`attributes` or `transform`) as a backstop to the in-code redaction in [logging](../../dotnet-api/references/logging.md).
- **Own telemetry**: keep `zpages` and `pprof` on loopback.

Receiver TLS keys: `receivers.otlp.protocols.grpc.tls` with `cert_file`, `key_file`, and `client_ca_file` (the last one requires client certificates, giving mTLS).

### Sizing, sampling, and cardinality

| Component | Starting point | What grows it |
| --- | --- | --- |
| Collector gateway | 500m CPU, 512 MiB to 1 GiB; `memory_limiter` at about 80% of the limit | Tail-sampling buffer: about `num_traces` times average trace size |
| Tempo (monolithic) | 1 CPU, 1 to 2 GiB | Span rate and retention; object storage beyond a laptop |
| Loki (single binary) | 1 CPU, 1 GiB | Active streams (label combinations), ingest MB/s |
| Prometheus | 1 CPU, about 2 GiB per million active series (rough) | Active series, retention, exemplars |

Treat these as starting points to measure against, not guarantees.

| | Head sampling | Tail sampling (Collector) |
| --- | --- | --- |
| Keeps errors and slow traces | Only by chance | Yes, by policy |
| Cost | Near zero | Memory proportional to buffered traces |
| Topology | None | All spans of a trace on one replica |

Practical default: SDK `parentbased_always_on`, gateway tail sampling (keep errors, keep slow, 5 to 10% of the rest), RED metrics from unsampled sources.

Cardinality control:

- **Loki labels**: only bounded values (service, namespace, environment, level). Never user ID, request ID, trace ID, or URL path; use structured metadata or the body.
- **Metrics**: no unbounded attributes; use the route template (`/orders/{id}`), not the raw URL.
- **Span metrics**: restrict `dimensions` to a few bounded attributes.
- **Prometheus**: keep `promote_resource_attributes` to labels you actually query by.

## Testing

### Static validation in CI

```bash
# Collector config (validates against the components in that exact image)
docker run --rm -v "$PWD/otel-collector-config.yaml:/c.yaml:ro" \
  otel/opentelemetry-collector-contrib:${OTELCOL_TAG} validate --config=/c.yaml

# Prometheus config and rules
docker run --rm --entrypoint promtool -v "$PWD:/w:ro" prom/prometheus:${PROMETHEUS_TAG} \
  check config /w/prometheus.yml
docker run --rm --entrypoint promtool -v "$PWD/rules:/r:ro" prom/prometheus:${PROMETHEUS_TAG} \
  check rules /r/recording.yml /r/alerts.yml

# Loki config (flag per Loki docs; verify for your version)
docker run --rm -v "$PWD/loki-config.yaml:/l.yaml:ro" grafana/loki:${LOKI_TAG} \
  -config.file=/l.yaml -verify-config

docker compose -f docker-compose.observability.yaml config -q
```

A config valid for contrib can fail on the core image because components are missing, so validate with the image you deploy.

### Smoke test with telemetrygen

```bash
docker compose -f docker-compose.observability.yaml up -d
curl -fsS http://localhost:13133/         # Collector health

docker run --rm --network observability_default \
  ghcr.io/open-telemetry/opentelemetry-collector-contrib/telemetrygen:<verify-tag> \
  traces --otlp-insecure --otlp-endpoint otel-collector:4317 --service smoke-test --traces 50
```

Flag names come from the telemetrygen README (verify for your version); `logs` and `metrics` subcommands exist as well. With tail sampling active, generated traces are 10% sampled and never errors, so send many or add a temporary `always_sample` policy for the smoke run.

### Automated end-to-end check

```csharp
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

[Trait("Category", "Stack")]
public sealed class ObservabilityStackSmokeTests
{
    private static readonly HttpClient Http = new();

    [Fact]
    public async Task Tempo_returns_traces_sent_to_the_collector()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        const string url = "http://localhost:3200/api/search?q=%7B%20resource.service.name%20%3D%20%22smoke-test%22%20%7D&limit=5";

        while (!cts.IsCancellationRequested)
        {
            try
            {
                var json = await Http.GetFromJsonAsync<JsonElement>(url, cts.Token);
                if (json.TryGetProperty("traces", out var t) && t.GetArrayLength() > 0) return;
            }
            catch (HttpRequestException) { /* backend still starting */ }

            await Task.Delay(TimeSpan.FromSeconds(2), cts.Token);
        }

        Assert.Fail("no smoke-test traces visible in Tempo within the timeout");
    }
}
```

Publish Tempo's port 3200 only through a test override file (`docker-compose.test.yaml`), never the main file. See [ci-cd](ci-cd.md) for running the stack as a pipeline service and [integration-testing](../../dotnet-testing/references/integration-testing.md) for test layout.

## Troubleshooting

| Symptom | Likely cause | Check or fix |
| --- | --- | --- |
| No data anywhere | Wrong endpoint or protocol (gRPC vs HTTP port) | `OTEL_EXPORTER_OTLP_ENDPOINT` and `_PROTOCOL`; add the `debug` exporter and read Collector logs |
| Connection refused between containers | Receiver bound to `localhost` | `endpoint: 0.0.0.0:4317` and `0.0.0.0:4318` |
| Spans dropped, refused counters rise | `memory_limiter` back-pressure | More memory, smaller `batch`, scale gateways, shed load upstream |
| Collector OOM-killed | `limit_mib` at or above the container limit, or huge tail buffer | `limit_mib` about 80% of the limit; lower `num_traces` or `decision_wait` |
| Partial traces after sampling | Spans split across replicas, or `decision_wait` too short | `loadbalancing` by trace ID; longer `decision_wait`; watch `otelcol_processor_tail_sampling_sampling_trace_dropped_too_early` |
| Loki 400 "malformed" for OTLP | Structured metadata disabled | `limits_config.allow_structured_metadata: true` |
| Loki 429 or stream limits | Too many unique label sets | Remove high-cardinality labels; review rate limits |
| Log labels exploding | IDs promoted to index labels | Keep them as structured metadata; fix `otlp_config` |
| Log has no trace link | `trace_id` missing, or derived-field matcher wrong | Confirm an active `Activity` at log time; test the matcher |
| No exemplars on panels | Storage flag off, SDK filter off, or `exemplarTraceIdDestinations` missing | `--enable-feature=exemplar-storage`; enable filter; check provisioning |
| Span metrics doubled | Tempo generator and `spanmetrics` both on | Keep one |

Collector self-metrics worth watching (read exact names from `:8888/metrics`): receiver accepted and refused spans, exporter sent and send-failed spans, exporter queue size.

## Critical Rules

1. Put `memory_limiter` first and `batch` last in every pipeline; processors run in the order listed.
2. Keep `limit_mib` below the container limit (about 80%) with a spike margin, or the OS kills the process before the limiter acts.
3. Declare every component and list it under `service`; unlisted components do nothing.
4. Bind receivers to `0.0.0.0` in containers; never publish backend ports without authentication in front.
5. Never use high-cardinality values as Loki labels or metric labels.
6. Tail sampling needs all spans of a trace on one Collector; use trace-ID load balancing when scaling out.
7. Compute RED and SLO metrics from unsampled sources.
8. Run exactly one span-metrics generator (connector or Tempo).
9. Pin image tags and validate configs (`otelcol validate`, `promtool`) in CI.
10. Secrets via environment or secret stores; Grafana anonymous access stays off.
11. Local filesystem storage is for development; use object storage in production.
12. Provision datasources, dashboards, and alerts as files.
13. Test correlation end to end: a log opens its trace, and a trace opens its logs.

---

## Anti-Patterns to Avoid

```yaml
# ❌ WRONG: batch before memory_limiter, so the limiter cannot protect the batch queue
processors: [batch, memory_limiter]

# ✅ CORRECT: memory_limiter first, batch last
processors: [memory_limiter, resource/env, filter/noise, batch]

# ❌ WRONG: receiver relies on the default endpoint, unreachable from other containers
receivers:
  otlp:
    protocols:
      grpc:

# ✅ CORRECT: explicit bind address
receivers:
  otlp:
    protocols:
      grpc:
        endpoint: 0.0.0.0:4317

# ❌ WRONG: user ID promoted to a Loki index label creates millions of streams
limits_config:
  otlp_config:
    resource_attributes:
      attributes_config:
        - action: index_label
          attributes: [user.id]

# ✅ CORRECT: keep it as structured metadata, query with {service_name="orders-api"} | user_id="42"
limits_config:
  otlp_config:
    resource_attributes:
      attributes_config:
        - action: structured_metadata
          attributes: [user.id]

# ❌ WRONG: both Tempo span-metrics and the spanmetrics connector produce RED metrics
exporters: [otlp/tempo, spanmetrics]   # while Tempo overrides also list span-metrics

# ✅ CORRECT: one source of span-derived metrics
exporters: [otlp/tempo, spanmetrics]   # and remove span-metrics from Tempo processors

# ❌ WRONG: anonymous admin Grafana and published backend ports
GF_AUTH_ANONYMOUS_ENABLED: "true"
GF_AUTH_ANONYMOUS_ORG_ROLE: Admin
ports: ["3100:3100", "9090:9090", "3200:3200"]

# ✅ CORRECT: authenticated Grafana on loopback, backends unpublished
GF_AUTH_ANONYMOUS_ENABLED: "false"
ports: ["127.0.0.1:3000:3000"]

# ❌ WRONG: floating tag and a secret literal in committed config
image: grafana/tempo:latest
headers: { Authorization: "Bearer abc123" }

# ✅ CORRECT: pinned tag from .env and environment substitution
image: grafana/tempo:${TEMPO_TAG:?set TEMPO_TAG}
headers: { Authorization: "Bearer ${env:OTLP_TOKEN}" }

# ❌ WRONG: editing an existing Loki schema entry in place
schema_config:
  configs:
    - from: 2024-04-01
      object_store: s3     # was filesystem; older data becomes unreadable

# ✅ CORRECT: keep the old entry and add a new one that starts in the future
schema_config:
  configs:
    - { from: 2024-04-01, store: tsdb, object_store: filesystem, schema: v13, index: { prefix: index_, period: 24h } }
    - { from: 2026-03-01, store: tsdb, object_store: s3, schema: v13, index: { prefix: index_, period: 24h } }
```

```csharp
// ❌ WRONG: per-signal exporter with a base URL and no signal path over HTTP/protobuf returns 404
.AddOtlpExporter(o => o.Endpoint = new Uri("http://otel-collector:4318"));

// ✅ CORRECT: env-driven UseOtlpExporter (OTEL_EXPORTER_OTLP_ENDPOINT=http://otel-collector:4318)
.UseOtlpExporter();

// ❌ WRONG: unbounded value as a metric tag
counter.Add(1, new KeyValuePair<string, object?>("user.id", userId));

// ✅ CORRECT: bounded tag (route template or outcome)
counter.Add(1, new KeyValuePair<string, object?>("outcome", "success"));
```

---

## Agent Gotchas

1. Agents define Collector components but forget to list them under `service.pipelines`; nothing is exported and no error appears.
2. Agents use the removed `logging` and `loki` exporters; use `debug` and `otlphttp` to Loki's `/otlp`.
3. Agents send OTLP gRPC to Loki's port 3100; Loki takes OTLP over HTTP.
4. Agents set the Prometheus exporter URL to `/api/v1/otlp/v1/metrics`; the `otlphttp` exporter appends `/v1/metrics`, so the endpoint is `.../api/v1/otlp`.
5. Agents forget `--web.enable-otlp-receiver`, `--web.enable-remote-write-receiver`, and `--enable-feature=exemplar-storage`.
6. Agents enable both Tempo span metrics and the `spanmetrics` connector.
7. Agents use `tail_sampling` in a non-contrib image, or in a multi-replica gateway without trace-ID routing.
8. Agents emit Tempo 2.x config (`ingester`, `compactor`) under a Tempo 3.x image; those blocks are removed in 3.0, so run `tempo-cli migrate config` first.
9. Agents use `latest` and invented tag numbers; verify tags against the registries.
10. Agents use `${VAR}` in Tempo or Loki files without enabling `-config.expand-env=true`.
11. Agents make `trace_id` a Loki label (it belongs in structured metadata) or use `localhost` between containers.

## Prerequisites

- Docker with Compose v2, or Kubernetes with Helm 3
- Contrib build of the OpenTelemetry Collector (`tail_sampling`, `k8sattributes`, `spanmetrics`, `loadbalancing`)
- Prometheus 3.x (OTLP receiver, UTF-8 names), Loki 3.x, Tempo 2.x or 3.x, a current Grafana
- .NET 10+ SDK with `OpenTelemetry.Extensions.Hosting`, `OpenTelemetry.Exporter.OpenTelemetryProtocol`, `OpenTelemetry.Instrumentation.AspNetCore`, `OpenTelemetry.Instrumentation.Http`, `OpenTelemetry.Instrumentation.Runtime`
- `promtool` (in the Prometheus image) and optionally `telemetrygen`

## Knowledge Sources

Paraphrased from:

- OpenTelemetry documentation: Collector configuration, `validate`, internal telemetry, extensions.
- Collector and contrib READMEs: `memory_limiter` and `tail_sampling`.
- Grafana Loki: OTLP ingestion, structured metadata, default index labels.
- Grafana Tempo: configuration reference, deployment modes, migration to 3.0.
- Prometheus: OpenTelemetry backend guide, feature flags.
- Grafana: provisioning and the Tempo data source.
- Multi-window burn-rate alerting from the Google SRE Workbook.

Not independently verified here: `spanmetrics` output metric names and `exemplars` option in your Collector version; `matcherType: label` in Grafana derived fields; `loki -verify-config` and Tempo flag names; `limits_config.otlp_config.attributes_config` action names (`index_label`, `structured_metadata`); Helm chart value names (`presets.kubernetesAttributes`); retention configuration location in Tempo 3.x; telemetrygen flags and image path; `OTEL_METRICS_EXEMPLAR_FILTER` in your .NET SDK version; whether `-config.expand-env=true` applies to your Tempo and Loki versions; Prometheus translated metric and label names (`service_name`, `http_response_status_code`) for your receiver settings; all image tags (placeholders).

## Related Skills

- [open-telemetry](../../dotnet-api/references/open-telemetry.md) - Application instrumentation and SDK setup
- [logging](../../dotnet-api/references/logging.md) - Structured logs and trace correlation in code
- [docker](docker.md) - Images, non-root users, Compose conventions
- [kubernetes](kubernetes.md) - Probes, limits, network policies, secrets
- [helm](helm.md) - Chart packaging and values
- [aspire](aspire.md) - Local dashboard and orchestration
- [ci-cd](ci-cd.md) - Pipelines that validate and deploy these configs
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Test hosting and containers

## References

- [OpenTelemetry Collector configuration](https://opentelemetry.io/docs/collector/configuration/)
- [Collector internal telemetry](https://opentelemetry.io/docs/collector/internal-telemetry/)
- [Collector contrib components](https://github.com/open-telemetry/opentelemetry-collector-contrib)
- [Tail sampling processor](https://github.com/open-telemetry/opentelemetry-collector-contrib/blob/main/processor/tailsamplingprocessor/README.md)
- [Memory limiter processor](https://github.com/open-telemetry/opentelemetry-collector/blob/main/processor/memorylimiterprocessor/README.md)
- [Grafana Tempo configuration](https://grafana.com/docs/tempo/latest/configuration/)
- [Migrate Tempo 2.x to 3.0](https://grafana.com/docs/tempo/latest/set-up-for-tracing/setup-tempo/migrate-to-3)
- [Loki: ingest logs with OpenTelemetry](https://grafana.com/docs/loki/latest/send-data/otel/)
- [Prometheus as an OpenTelemetry backend](https://prometheus.io/docs/guides/opentelemetry/)
- [Grafana provisioning](https://grafana.com/docs/grafana/latest/administration/provisioning/)
- [Configure the Tempo data source](https://grafana.com/docs/grafana/latest/datasources/tempo/configure-tempo-data-source/)
- [OpenTelemetry .NET](https://opentelemetry.io/docs/languages/dotnet/)
