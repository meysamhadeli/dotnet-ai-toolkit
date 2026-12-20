---
type: 'llm'
weight: 2
---

PASS if the Deployment sets pod and container `securityContext` with `runAsNonRoot: true`, a non-zero `runAsUser` (1654 for the .NET chiseled image), `allowPrivilegeEscalation: false`, `readOnlyRootFilesystem: true`, `capabilities.drop: [ALL]`, and `seccompProfile.type: RuntimeDefault`, and adds writable `emptyDir` mounts where the app needs `/tmp` or Data Protection keys. FAIL if the pod runs as root, sets `privileged: true`, leaves the root filesystem writable, or omits the restricted PSS securityContext fields.
