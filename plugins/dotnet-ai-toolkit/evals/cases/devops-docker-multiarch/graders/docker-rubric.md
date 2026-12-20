---
type: 'llm'
weight: 2
---

PASS if the answer builds the image with the SDK container publish (`-t:PublishContainer`), sets multi-arch with `ContainerRuntimeIdentifiers` to `linux-x64;linux-arm64`, and uses the smallest runtime image (`mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled`, `ContainerFamily=noble-chiseled`, or a chiseled multi-stage Dockerfile). FAIL if it uses a non-chiseled `aspnet:10.0` runtime, `aspnet:10.0-bookworm-slim` as the minimal choice, or builds each architecture with separate manual `docker buildx` steps without mentioning SDK container publish or chiseled images.
