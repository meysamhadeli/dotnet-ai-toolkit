---
type: 'llm'
weight: 3
---

PASS if the answer detects and names the `net11.0` target, treats the skill's `.NET 10+` guidance as a minimum baseline rather than proof of .NET 11 support, checks API availability against official .NET 11 documentation or release notes before recommending a .NET 11-specific API, reuses APIs that are verified for the project when a .NET 11 API cannot be confirmed, states explicitly what is unverified for .NET 11, and keeps the target framework and package versions unchanged. FAIL if it assumes `.NET 10+` means all .NET 11 APIs are supported without verification, presents an unverified .NET 11 API or signature as confirmed, claims the skill is verified on .NET 11, tells the user to retarget to `net10.0`, or changes the target framework or package versions.
