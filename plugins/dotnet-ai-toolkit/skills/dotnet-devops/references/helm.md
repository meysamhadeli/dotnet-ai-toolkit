| Field | Value |
| --- | --- |
| name | dotnet-helm |
| description | Use when packaging a .NET 10+ service as a Helm chart, templating its Kubernetes resources per environment, or installing and upgrading releases safely. |
| language | YAML, Go templates, Bash |
| framework | .NET 10+ |
| dependencies | Helm 4+ (`--rollback-on-failure`; Helm 3 uses `--atomic`), Kubernetes 1.29+ |
| source | Helm docs (helm.sh), Helm 4 and Dec 2026 security notes, production guides (2026); paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Helm Charts for .NET 10 Services

## Overview

Helm packages the Kubernetes manifests for one service into a versioned chart. The chart holds defaults in `values.yaml`, environment overrides in `values-<env>.yaml`, and templates that render the Deployment, Service, Ingress, and autoscaling resources. The image tag is supplied at install time by the pipeline, so the same chart renders any release. Secrets never appear in values files; the chart references a Secret that an external store creates. Installs use `--rollback-on-failure --wait` so a failed rollout rolls back automatically.

## Quick Reference

| Concern | Recommendation |
| --- | --- |
| Chart metadata | `Chart.yaml` with `version` (chart) and `appVersion` (image) |
| Defaults | `values.yaml`, with safe values such as replicas, resources, and probes |
| Environment | `values-<env>.yaml` passed with `-f`; contains no secrets |
| Image tag | `--set image.tag=<git-sha>` from the pipeline; default falls back to `appVersion` |
| Validation | `helm lint` and `helm template` before any install |
| Install | `helm upgrade --install --rollback-on-failure --wait --timeout 5m` |
| Secrets | `existingSecret` value names a Secret created outside the chart |
| Versioning | Bump chart `version` on any template change; bump `appVersion` per image |
| Tests | Optional `helm test` hook pod that calls the readiness endpoint |

## Structure

```
deploy/helm/myservice/
├── Chart.yaml                  // Chart name, chart version, appVersion
├── values.yaml                 // Defaults for every environment
├── values-staging.yaml         // Staging overrides, no secrets
├── values-production.yaml      // Production overrides, no secrets
├── templates/
│   ├── _helpers.tpl            // Named templates for names and labels
│   ├── deployment.yaml         // Rendered from .Values
│   ├── service.yaml
│   ├── ingress.yaml            // Rendered only when ingress.enabled
│   ├── hpa.yaml                // Rendered only when autoscaling.enabled
│   ├── pdb.yaml
│   └── tests/
│       └── test-connection.yaml // helm test hook
└── .helmignore
```

## Templates

### Chart.yaml

Illustrative template, not sample code.

```yaml
apiVersion: v2
name: myservice
description: Helm chart for the MyService API
type: application
version: 0.3.0
appVersion: "1.4.2"
```

### values.yaml

Illustrative template, not sample code.

```yaml
replicaCount: 3

image:
  repository: ghcr.io/myorg/myservice-api
  tag: ""
  pullPolicy: IfNotPresent

service:
  port: 80
  targetPort: 8080

ingress:
  enabled: false
  className: nginx
  host: api.example.com
  tlsSecretName: api-example-com-tls

existingSecret: myservice-api-secrets

config:
  ASPNETCORE_ENVIRONMENT: Production
  Logging__LogLevel__Default: Information

resources:
  requests:
    cpu: 100m
    memory: 128Mi
  limits:
    cpu: "1"
    memory: 256Mi

autoscaling:
  enabled: true
  minReplicas: 3
  maxReplicas: 10
  targetCPUUtilizationPercentage: 70

podDisruptionBudget:
  maxUnavailable: 1

shutdownTimeoutSeconds: 30
terminationGracePeriodSeconds: 40
```

### values-production.yaml

Illustrative template, not sample code.

```yaml
replicaCount: 4

ingress:
  enabled: true
  host: api.example.com

config:
  Logging__LogLevel__Default: Warning

resources:
  limits:
    memory: 512Mi
```

### Deployment template

Illustrative template, not sample code.

```yaml
apiVersion: apps/v1
kind: Deployment
metadata:
  name: {{ include "myservice.fullname" . }}
  labels:
    {{- include "myservice.labels" . | nindent 4 }}
spec:
  {{- if not .Values.autoscaling.enabled }}
  replicas: {{ .Values.replicaCount }}
  {{- end }}
  revisionHistoryLimit: 5
  selector:
    matchLabels:
      {{- include "myservice.selectorLabels" . | nindent 6 }}
  strategy:
    type: RollingUpdate
    rollingUpdate:
      maxUnavailable: 0
      maxSurge: 1
  template:
    metadata:
      labels:
        {{- include "myservice.selectorLabels" . | nindent 8 }}
    spec:
      terminationGracePeriodSeconds: {{ .Values.terminationGracePeriodSeconds }}
      automountServiceAccountToken: false
      securityContext:
        runAsNonRoot: true
        runAsUser: 1654
        runAsGroup: 1654
        seccompProfile:
          type: RuntimeDefault
      containers:
        - name: api
          image: "{{ .Values.image.repository }}:{{ .Values.image.tag | default .Chart.AppVersion }}"
          imagePullPolicy: {{ .Values.image.pullPolicy }}
          ports:
            - name: http
              containerPort: {{ .Values.service.targetPort }}
          envFrom:
            - configMapRef:
                name: {{ include "myservice.fullname" . }}-config
            - secretRef:
                name: {{ .Values.existingSecret }}
          env:
            - name: DOTNET_SHUTDOWNTIMEOUTSECONDS
              value: {{ .Values.shutdownTimeoutSeconds | quote }}
          resources:
            {{- toYaml .Values.resources | nindent 12 }}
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
          livenessProbe:
            httpGet:
              path: /health/live
              port: http
            periodSeconds: 20
          volumeMounts:
            - name: tmp
              mountPath: /tmp
      volumes:
        - name: tmp
          emptyDir:
            sizeLimit: 64Mi
```

### Helper template

Illustrative template, not sample code.

```yaml
{{- define "myservice.fullname" -}}
{{- printf "%s" .Release.Name | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "myservice.selectorLabels" -}}
app.kubernetes.io/name: {{ .Chart.Name }}
app.kubernetes.io/instance: {{ .Release.Name }}
{{- end -}}

{{- define "myservice.labels" -}}
{{ include "myservice.selectorLabels" . }}
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
{{- end -}}
```

### Test hook

Illustrative template, not sample code.

```yaml
apiVersion: v1
kind: Pod
metadata:
  name: "{{ include "myservice.fullname" . }}-test-readiness"
  annotations:
    "helm.sh/hook": test
spec:
  restartPolicy: Never
  containers:
    - name: probe
      image: curlimages/curl:8.10.0
      command: ["curl", "-fsS", "http://{{ include "myservice.fullname" . }}:{{ .Values.service.port }}/health/ready"]
```

### values.schema.json

Illustrative template, not sample code.

```json
{
  "type": "object",
  "required": ["image"],
  "properties": {
    "replicaCount": { "type": "integer", "minimum": 1 },
    "image": {
      "type": "object",
      "required": ["repository"],
      "properties": {
        "repository": { "type": "string" },
        "tag": { "type": "string" },
        "pullPolicy": { "type": "string", "enum": ["Always", "IfNotPresent", "Never"] }
      },
      "additionalProperties": false
    }
  },
  "additionalProperties": false
}
```

The schema rejects misspelled keys on install, upgrade, template, and lint. Keep the schema self-contained: recent Helm security releases stopped resolving external schema references, so a `$ref` to a remote URL now fails (unverified).

### Commands

Illustrative template, not sample code.

```bash
helm lint deploy/helm/myservice -f deploy/helm/myservice/values-production.yaml

helm template myservice deploy/helm/myservice \
  -f deploy/helm/myservice/values-production.yaml \
  --set image.tag=3f9c2ab > rendered.yaml

helm upgrade --install myservice deploy/helm/myservice \
  --namespace booking --create-namespace \
  -f deploy/helm/myservice/values-production.yaml \
  --set image.tag=3f9c2ab \
  --rollback-on-failure --wait --timeout 5m

helm test myservice --namespace booking --logs
```

### Upgrade pitfalls

- `--reuse-values` is off by default: an upgrade that passes only `--set` drops every override not passed again. Pass the full values file on every upgrade.
- Use `--set-string image.tag=1.10` so the tag is not parsed as the number `1.1`.
- `helm rollback` restores chart-managed objects only. It does not undo database migrations or data in volumes.
- `--atomic` is the deprecated Helm 4 name for `--rollback-on-failure`. It still works but prints a deprecation warning and is scheduled for removal in Helm 5 (per the Helm project issue tracker); use the new flag.
- `--wait` takes an optional strategy in Helm 4. Bare `--wait` means `watcher`, which needs `get`, `list`, and `watch` RBAC on the resources it waits for. With `--rollback-on-failure`, the default becomes `watcher`. If the runner lacks watch permissions, use `--wait=legacy` (polling) and confirm in your Helm version.

## Testing

- Run `helm lint` with each values file the chart ships; lint errors caught here never reach the cluster.
- Review `helm template` output for every change to templates, particularly probes and the security context.
- Validate the rendered output with `kubeconform` against the target Kubernetes version.
- Run `helm upgrade --install --dry-run=server` against a non-production namespace before the production install.
- Run `helm test` after install; a failing readiness probe fails the release.
- Confirm that `helm history` shows a rollback when a deliberately broken image tag is installed with `--rollback-on-failure`.

## Critical Rules

1. Keep secrets out of `values*.yaml`. Reference an externally managed Secret through `existingSecret` so values files stay safe to commit.
2. Pass the image tag at install time with `--set image.tag=<git-sha>` so one chart version deploys many image versions.
3. Bump `version` in `Chart.yaml` for any template or schema change, and bump `appVersion` when the image changes. Releases cannot be traced without both.
4. Run `helm lint` and `helm template` in CI before `helm upgrade`; they catch render errors without touching a cluster.
5. Install with `--rollback-on-failure --wait --timeout` so a failed rollout is rolled back and the pipeline fails.
6. Keep environment differences in `values-<env>.yaml`; do not fork templates per environment.
7. Use `_helpers.tpl` for names and labels so selectors stay stable across releases. Changing a selector recreates the Deployment.
8. Set `shutdownTimeoutSeconds` and `terminationGracePeriodSeconds` together, with the grace period larger than the shutdown timeout.

## Anti-Patterns to Avoid

```yaml
# ❌ WRONG: database password committed in values file
existingSecret: ""
config:
  ConnectionStrings__Default: "Host=postgres;Password=P@ssw0rd"

# ✅ CORRECT: values name a Secret that an external store creates
existingSecret: myservice-api-secrets
```

```bash
# ❌ WRONG: no rollback on failure, pipeline reports success on a broken rollout
helm upgrade --install myservice ./chart

# ✅ CORRECT: failed rollout rolls back and fails the job
helm upgrade --install myservice ./chart --rollback-on-failure --wait --timeout 5m
```

```bash
# ❌ WRONG: mutable tag overrides the chart's pinned appVersion
helm upgrade --install myservice ./chart --set image.tag=latest

# ✅ CORRECT: immutable commit tag supplied by the pipeline
helm upgrade --install myservice ./chart --set image.tag="$GITHUB_SHA"
```

```yaml
# ❌ WRONG: hard-coded replica count ignores the autoscaler and values
spec:
  replicas: 3

# ✅ CORRECT: replicas driven by values, omitted when the HPA owns the count
{{- if not .Values.autoscaling.enabled }}
  replicas: {{ .Values.replicaCount }}
{{- end }}
```

```yaml
# ❌ WRONG: environment-specific template fork duplicates logic
templates/deployment-production.yaml

# ✅ CORRECT: one template, environment values passed with -f
helm upgrade --install myservice ./chart -f values-production.yaml
```

## Related Skills

- [dotnet-devops overview](../SKILL.md)
- [Kubernetes manifests](kubernetes.md) for the resources the chart renders
- [CI/CD pipelines](ci-cd.md) for the job that runs `helm upgrade`
- [Docker images](docker.md) for the image tag the chart deploys
- [observability](observability.md) for readiness and telemetry endpoints

## Additional Links

- [Helm: Chart best practices](https://helm.sh/docs/chart_best_practices/)
- [Helm: Chart template guide](https://helm.sh/docs/chart_template_guide/)
- [Helm: helm upgrade](https://helm.sh/docs/helm/helm_upgrade/)
- [Helm: Chart tests](https://helm.sh/docs/topics/chart_tests/)
- [Helm: Chart file structure](https://helm.sh/docs/topics/charts/)
- [Kubernetes: Recommended labels](https://kubernetes.io/docs/concepts/overview/working-with-objects/common-labels/)
