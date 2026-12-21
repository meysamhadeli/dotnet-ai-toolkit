#!/usr/bin/env python3
"""Report newer major releases for .NET and packages tracked by the skills.

Reads release-tracking.json, queries the .NET release index and the NuGet flat
container index, and prints a Markdown report. Exits without failing so a
scheduled workflow can decide whether to open a review issue.
"""

from __future__ import annotations

import json
import pathlib
import re
import sys
import urllib.error
import urllib.request

ROOT = pathlib.Path(__file__).resolve().parents[1]
CONFIG = ROOT / "release-tracking.json"
NUGET_INDEX = "https://api.nuget.org/v3-flatcontainer/{package}/index.json"
DOTNET_RELEASES = "https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json"


def fetch_json(url: str) -> object:
    request = urllib.request.Request(url, headers={"User-Agent": "dotnet-ai-toolkit-release-monitor"})
    with urllib.request.urlopen(request, timeout=30) as response:
        return json.load(response)


def stable_versions(versions: list[str]) -> list[tuple[tuple[int, int, int], str]]:
    parsed = []
    for version in versions:
        if "-" in version:
            continue
        match = re.fullmatch(r"(\d+)\.(\d+)\.(\d+)", version)
        if match:
            parsed.append((tuple(int(part) for part in match.groups()), version))
    return parsed


def check_dotnet(config: dict) -> list[str]:
    verified_major = int(config.get("verified_major", 10))
    rows = []
    try:
        data = fetch_json(DOTNET_RELEASES)
    except (urllib.error.URLError, ValueError) as error:
        rows.append(f"| .NET SDK | {verified_major} | unavailable ({error}) | REVIEW | all references |")
        return rows

    channels = []
    for release in data.get("releases-index", []):
        channel = release.get("channel-version", "")
        match = re.fullmatch(r"(\d+)\.(\d+)", channel)
        if match:
            channels.append((int(match.group(1)), channel, release.get("latest-sdk", "")))
    if not channels:
        rows.append(f"| .NET SDK | {verified_major} | unavailable (no channels) | REVIEW | all references |")
        return rows

    current = max((item for item in channels if item[0] == verified_major), default=None)
    newer = sorted((item for item in channels if item[0] > verified_major), reverse=True)
    if newer:
        latest = newer[0]
        status = "REVIEW"
        references = ", ".join(config.get("references", ["all references"]))
        rows.append(
            f"| .NET SDK | {verified_major} | {latest[1]} (SDK {latest[2]}) | {status} | {references} |"
        )
    else:
        current_text = f"{current[1]} (SDK {current[2]})" if current else "unknown"
        rows.append(f"| .NET SDK | {verified_major} | {current_text} | OK | all references |")
    return rows


def check_package(package: dict) -> str:
    package_id = package["id"]
    verified_major = int(package["verified_major"])
    references = ", ".join(package.get("references", []))
    try:
        data = fetch_json(NUGET_INDEX.format(package=package_id.lower()))
    except (urllib.error.URLError, ValueError) as error:
        return f"| {package_id} | {verified_major} | unavailable ({error}) | REVIEW | {references} |"

    stable = stable_versions(data.get("versions", []))
    if not stable:
        return f"| {package_id} | {verified_major} | unavailable (no stable version) | REVIEW | {references} |"

    latest_version = max(stable)[1]
    latest_major = int(latest_version.split(".")[0])
    status = "REVIEW" if latest_major > verified_major else "OK"
    return f"| {package_id} | {verified_major} | {latest_version} | {status} | {references} |"


def main() -> int:
    with CONFIG.open(encoding="utf-8") as handle:
        config = json.load(handle)

    rows = check_dotnet(config.get("dotnet", {}))
    rows.extend(check_package(package) for package in config.get("packages", []))

    print("| Tracked item | Verified major | Latest stable | Status | References to review |")
    print("| --- | --- | --- | --- | --- |")
    for row in rows:
        print(row)
    review = any("| REVIEW |" in row for row in rows)
    print()
    print(f"REVIEW_NEEDED: {'yes' if review else 'no'}")
    print(
        "No skill content is changed automatically. Review the release notes and migration guide, "
        "verify the affected APIs against the new version, then update the reference metadata "
        "and version-gated guidance."
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
