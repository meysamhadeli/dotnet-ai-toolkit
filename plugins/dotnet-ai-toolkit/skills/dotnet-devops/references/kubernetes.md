| Field | Value |
| --- | --- |
| name | dotnet-kubernetes |
| description | Use when writing or reviewing Kubernetes manifests for .NET 10+ services: Deployments, probes, security context, config injection, Services, Ingress, autoscaling, and disruption budgets. |
| language | YAML |
| framework | .NET 10+ |
| dependencies | Kubernetes 1.29+, Gateway API implementation, metrics-server (for HPA) |
| source | Kubernetes docs (Pod Security Admission labels, kubernetes.io), Gateway API docs, ingress-nginx retirement notices (March 2026, secondary reporting), Pulumi and OneEnv production checklists (2026); paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Kubernetes for .NET 10 Services

## Overview

Each service runs as a Deployment of pods built from the image in [docker.md](docker.md). Probes separate liveness from readiness so the cluster restarts only broken processes and withholds traffic only from unready ones. The pod security context enforces the non-root user, a read-only root filesystem, and no added capabilities. Shutdown timing is aligned: the pod's `terminationGracePeriodSeconds` is longer than the ASP.NET Core host shutdown timeout, so the host can drain in-flight requests before SIGKILL. Manifests in this reference use `apps/v1` and `networking.k8s.io/v1`.

## Quick Reference

| Concern | Recommendation |
| --- | --- |
| Workload | `Deployment` with `apps/v1` |
| Image | Pinned tag or digest; never `latest` |
| Probes | `startupProbe` for slow start, `readinessProbe` for traffic, `livenessProbe` for restart; use distinct endpoints |
| Rollout | `maxUnavailable: 0`, `maxSurge: 1` for stateless services with two or more replicas |
| Resources | CPU and memory requests; memory limit; CPU limit only when throttling is acceptable |
| Security | `runAsNonRoot: true`, `runAsUser: 1654`, `allowPrivilegeEscalation: false`, `readOnlyRootFilesystem: true`, `capabilities.drop: [ALL]`, `seccompProfile: RuntimeDefault` |
| Config | `ConfigMap` through `envFrom`; `Secret` through `secretRef` populated by an external secret store |
| Shutdown | `terminationGracePeriodSeconds` greater than `DOTNET_SHUTDOWNTIMEOUTSECONDS` |
| Spread | `topologySpreadConstraints` across zones, or pod anti-affinity across nodes |
| Scaling | `HorizontalPodAutoscaler` with `autoscaling/v2` |
| Availability | `PodDisruptionBudget` with `policy/v1` |
| Exposure | `Service` (ClusterIP) and Gateway API `HTTPRoute`; `Ingress` only on clusters that already run it |

## Structure

```
deploy/kubernetes/myservice/
├── deployment.yaml             // Pod spec, probes, security context, rollout
├── service.yaml               // ClusterIP service on port 80 to container 8080
├── ingress.yaml               // TLS host and path routing
├── configmap.yaml             // Non-secret settings
├── hpa.yaml                   // Replica range and CPU target
└── pdb.yaml                   // Maximum voluntary disruption
```

## Templates

### Deployment

Illustrative template, not sample code.

```yaml
apiVersion: apps/v1
kind: Deployment
metadata:
  name: myservice-api
  labels:
    app.kubernetes.io/name: myservice-api
    app.kubernetes.io/part-of: myservice
spec:
  replicas: 3
  revisionHistoryLimit: 5
  selector:
    matchLabels:
      app.kubernetes.io/name: myservice-api
  strategy:
    type: RollingUpdate
    rollingUpdate:
      maxUnavailable: 0
      maxSurge: 1
  template:
    metadata:
      labels:
        app.kubernetes.io/name: myservice-api
    spec:
      terminationGracePeriodSeconds: 40
      automountServiceAccountToken: false
      securityContext:
        runAsNonRoot: true
        runAsUser: 1654
        runAsGroup: 1654
        seccompProfile:
          type: RuntimeDefault
      topologySpreadConstraints:
        - maxSkew: 1
          topologyKey: topology.kubernetes.io/zone
          whenUnsatisfiable: ScheduleAnyway
          labelSelector:
            matchLabels:
              app.kubernetes.io/name: myservice-api
      containers:
        - name: api
          image: ghcr.io/myorg/myservice-api:1.4.2
          imagePullPolicy: IfNotPresent
          ports:
            - name: http
              containerPort: 8080
          envFrom:
            - configMapRef:
                name: myservice-api-config
            - secretRef:
                name: myservice-api-secrets
          env:
            - name: DOTNET_SHUTDOWNTIMEOUTSECONDS
              value: "30"
          resources:
            requests:
              cpu: 100m
              memory: 128Mi
            limits:
              cpu: "1"
              memory: 256Mi
          securityContext:
            allowPrivilegeEscalation: false
            readOnlyRootFilesystem: true
            capabilities:
              drop: ["ALL"]
          startupProbe:
            httpGet:
              path: /health/live
              port: http
            periodSeconds: 2
            failureThreshold: 30
          readinessProbe:
            httpGet:
              path: /health/ready
              port: http
            periodSeconds: 10
            failureThreshold: 3
          livenessProbe:
            httpGet:
              path: /health/live
              port: http
            periodSeconds: 20
            failureThreshold: 3
          volumeMounts:
            - name: tmp
              mountPath: /tmp
      volumes:
        - name: tmp
          emptyDir:
            sizeLimit: 64Mi
```

### Service and Ingress

Illustrative template, not sample code.

```yaml
apiVersion: v1
kind: Service
metadata:
  name: myservice-api
spec:
  type: ClusterIP
  selector:
    app.kubernetes.io/name: myservice-api
  ports:
    - name: http
      port: 80
      targetPort: http
---
apiVersion: networking.k8s.io/v1
kind: Ingress
metadata:
  name: myservice-api
spec:
  ingressClassName: nginx
  tls:
    - hosts: ["api.example.com"]
      secretName: api-example-com-tls
  rules:
    - host: api.example.com
      http:
        paths:
          - path: /
            pathType: Prefix
            backend:
              service:
                name: myservice-api
                port:
                  name: http
```

### Gateway API route (preferred for new clusters)

Illustrative template, not sample code.

```yaml
apiVersion: gateway.networking.k8s.io/v1
kind: HTTPRoute
metadata:
  name: myservice-api
spec:
  parentRefs:
    - name: public-gateway
      namespace: gateway-system
  hostnames: ["api.example.com"]
  rules:
    - matches:
        - path:
            type: PathPrefix
            value: /
      backendRefs:
        - name: myservice-api
          port: 80
```

The ingress-nginx project stopped releases and security fixes after March 2026. New clusters should expose services through a Gateway API implementation; keep the `Ingress` template only for clusters that already run a supported ingress controller.

### ConfigMap

Illustrative template, not sample code.

```yaml
apiVersion: v1
kind: ConfigMap
metadata:
  name: myservice-api-config
data:
  ASPNETCORE_ENVIRONMENT: Production
  Logging__LogLevel__Default: Information
  OpenTelemetry__Endpoint: http://otel-collector:4317
```

Secrets are not defined in Git. An external secret operator or the cloud secret store creates `myservice-api-secrets` in the cluster, and the Deployment references it by name only.

### HorizontalPodAutoscaler and PodDisruptionBudget

Illustrative template, not sample code.

```yaml
apiVersion: autoscaling/v2
kind: HorizontalPodAutoscaler
metadata:
  name: myservice-api
spec:
  scaleTargetRef:
    apiVersion: apps/v1
    kind: Deployment
    name: myservice-api
  minReplicas: 3
  maxReplicas: 10
  metrics:
    - type: Resource
      resource:
        name: cpu
        target:
          type: Utilization
          averageUtilization: 70
---
apiVersion: policy/v1
kind: PodDisruptionBudget
metadata:
  name: myservice-api
spec:
  maxUnavailable: 1
  selector:
    matchLabels:
      app.kubernetes.io/name: myservice-api
```

### Health endpoints in the host

Illustrative template, not sample code.

```csharp
app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false
});

app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready")
});
```

Liveness returns healthy whenever the process can answer. Readiness includes dependency checks, so a database outage removes the pod from load balancing without restarting it.

### Namespace and default-deny NetworkPolicy

Illustrative template, not sample code.

```yaml
apiVersion: v1
kind: Namespace
metadata:
  name: myservice
  labels:
    pod-security.kubernetes.io/enforce: restricted
---
apiVersion: networking.k8s.io/v1
kind: NetworkPolicy
metadata:
  name: default-deny-ingress
  namespace: myservice
spec:
  podSelector: {}
  policyTypes:
    - Ingress
```

The `restricted` label enforces the Pod Security Standard `restricted` profile. Add explicit NetworkPolicies that allow only the required ingress sources after the default-deny policy.

## Testing

- Validate manifests with `kubectl apply --dry-run=server -f deploy/kubernetes/myservice/`.
- Check the security policy with `kubectl auth can-i` and a Pod Security admission dry run: `kubectl label --dry-run=server --overwrite ns <ns> pod-security.kubernetes.io/enforce=restricted`.
- Scan manifests with `kubeconform` against the target Kubernetes version and `kube-linter` for policy violations.
- Exercise a rollout: change the image tag, watch `kubectl rollout status deployment/myservice-api`, and confirm no failed requests in a load test.
- Test shutdown: `kubectl delete pod <name>` during a slow request and confirm the request completes before the pod exits.
- Confirm the HPA reads metrics with `kubectl get hpa myservice-api` and shows a numeric target, not `<unknown>`.

## Critical Rules

1. Pin the image tag or digest. A `latest` tag makes rollbacks and audits unreliable.
2. Use separate endpoints for liveness and readiness. A liveness check that calls the database restarts healthy pods during a database outage.
3. Set `runAsNonRoot: true` with `runAsUser: 1654`. Kubernetes cannot verify a named user such as `app` for `runAsNonRoot`.
4. Keep `readOnlyRootFilesystem: true` and mount an `emptyDir` at `/tmp`. Add a writable mount for the ASP.NET Core Data Protection key path when keys are not persisted elsewhere.
5. Set `terminationGracePeriodSeconds` above `DOTNET_SHUTDOWNTIMEOUTSECONDS` so the host finishes draining before the kubelet sends SIGKILL.
6. Use `maxUnavailable: 0` for stateless services with at least two replicas. With one replica, `maxUnavailable: 0` and `maxSurge: 1` is the only zero-downtime choice.
7. Spread replicas across zones with `topologySpreadConstraints` and protect them with a `PodDisruptionBudget` so node drains do not remove every replica.
8. Inject secrets only by reference (`secretRef`, `secretKeyRef`) and never inline them in a Deployment or ConfigMap.

## Anti-Patterns to Avoid

```yaml
# ❌ WRONG: mutable tag, different code on every pod restart
image: ghcr.io/myorg/myservice-api:latest

# ✅ CORRECT: immutable version tag written by the pipeline
image: ghcr.io/myorg/myservice-api:1.4.2
```

```yaml
# ❌ WRONG: liveness probe checks dependencies, restarts pods during a database outage
livenessProbe:
  httpGet:
    path: /health
    port: http

# ✅ CORRECT: liveness checks only the process; readiness checks dependencies
livenessProbe:
  httpGet:
    path: /health/live
    port: http
readinessProbe:
  httpGet:
    path: /health/ready
    port: http
```

```yaml
# ❌ WRONG: connection string with password inline in the Deployment
env:
  - name: ConnectionStrings__Default
    value: "Host=postgres;Password=P@ssw0rd"

# ✅ CORRECT: value referenced from a Secret created outside Git
envFrom:
  - secretRef:
      name: myservice-api-secrets
```

```yaml
# ❌ WRONG: privilege escalation allowed, writable root filesystem, all capabilities
securityContext:
  allowPrivilegeEscalation: true
  readOnlyRootFilesystem: false

# ✅ CORRECT: hardened container with no added capabilities
securityContext:
  allowPrivilegeEscalation: false
  readOnlyRootFilesystem: true
  capabilities:
    drop: ["ALL"]
```

```yaml
# ❌ WRONG: single replica with maxUnavailable 1 takes the service down on every rollout
strategy:
  rollingUpdate:
    maxUnavailable: 1
    maxSurge: 0

# ✅ CORRECT: new pod becomes ready before an old pod is removed
strategy:
  rollingUpdate:
    maxUnavailable: 0
    maxSurge: 1
```

## Related Skills

- [dotnet-devops overview](../SKILL.md)
- [Docker images](docker.md) for the image these manifests run
- [Helm charts](helm.md) for templating these manifests per environment
- [CI/CD pipelines](ci-cd.md) for how the image tag reaches the cluster
- [observability](observability.md) for health checks and telemetry

## Additional Links

- [Kubernetes: Deployments](https://kubernetes.io/docs/concepts/workloads/controllers/deployment/)
- [Kubernetes: Configure liveness, readiness and startup probes](https://kubernetes.io/docs/tasks/configure-pod-container/configure-liveness-readiness-startup-probes/)
- [Kubernetes: Pod security context](https://kubernetes.io/docs/tasks/configure-pod-container/security-context/)
- [Kubernetes: Pod topology spread constraints](https://kubernetes.io/docs/concepts/scheduling-eviction/topology-spread-constraints/)
- [Kubernetes: Horizontal Pod Autoscaling](https://kubernetes.io/docs/tasks/run-application/horizontal-pod-autoscale/)
- [Kubernetes: Ingress](https://kubernetes.io/docs/concepts/services-networking/ingress/)
- [ASP.NET Core: Generic Host shutdown timeout](https://learn.microsoft.com/dotnet/core/extensions/generic-host#host-shutdown)
- [ASP.NET Core: Health checks](https://learn.microsoft.com/aspnet/core/host-and-deploy/health-checks)
