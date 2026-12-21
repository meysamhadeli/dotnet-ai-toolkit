// Reports newer major releases for .NET and packages tracked by the skills.
// Reads release-tracking.json, queries the .NET release index and the NuGet flat
// container index, and prints a Markdown report. Always exits 0 so the scheduled
// workflow can decide whether to open a review issue.

using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

const string NuGetIndex = "https://api.nuget.org/v3-flatcontainer/{0}/index.json";
const string DotnetReleases = "https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json";

var configPath = args.Length > 0 ? args[0] : FindConfig();
if (configPath is null)
{
    Console.Error.WriteLine("release-tracking.json not found.");
    return 0;
}

using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
http.DefaultRequestHeaders.UserAgent.ParseAdd("dotnet-ai-toolkit-release-monitor");

using var document = JsonDocument.Parse(await File.ReadAllTextAsync(configPath));
var root = document.RootElement;

var rows = new List<string>();
rows.AddRange(await CheckDotnetAsync());
foreach (var package in root.GetProperty("packages").EnumerateArray())
{
    rows.Add(await CheckPackageAsync(package));
}

Console.WriteLine("| Tracked item | Verified major | Latest stable | Status | References to review |");
Console.WriteLine("| --- | --- | --- | --- | --- |");
foreach (var row in rows)
{
    Console.WriteLine(row);
}
Console.WriteLine();
Console.WriteLine($"REVIEW_NEEDED: {(rows.Any(row => row.Contains("| REVIEW |")) ? "yes" : "no")}");
Console.WriteLine(
    "No skill content is changed automatically. Review the release notes and migration guide, " +
    "verify the affected APIs against the new version, then update the reference metadata " +
    "and version-gated guidance.");
return 0;

async Task<JsonDocument?> FetchJsonAsync(string url)
{
    try
    {
        return await http.GetFromJsonAsync<JsonDocument>(url);
    }
    catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
    {
        return null;
    }
}

static IEnumerable<string> References(JsonElement element)
{
    return element.TryGetProperty("references", out var references)
        ? references.EnumerateArray().Select(item => item.GetString() ?? string.Empty)
        : [];
}

async Task<List<string>> CheckDotnetAsync()
{
    var config = root.GetProperty("dotnet");
    var verifiedMajor = config.GetProperty("verified_major").GetInt32();
    var references = string.Join(", ", References(config));
    if (references.Length == 0)
    {
        references = "all references";
    }

    var data = await FetchJsonAsync(DotnetReleases);
    if (data is null)
    {
        return [$"| .NET SDK | {verifiedMajor} | unavailable | REVIEW | {references} |"];
    }

    var channels = new List<(int Major, string Channel, string LatestSdk)>();
    foreach (var release in data.RootElement.GetProperty("releases-index").EnumerateArray())
    {
        var channel = release.TryGetProperty("channel-version", out var channelValue) ? channelValue.GetString() ?? string.Empty : string.Empty;
        var match = Regex.Match(channel, @"^(\d+)\.\d+$");
        if (match.Success)
        {
            var latestSdk = release.TryGetProperty("latest-sdk", out var sdkValue) ? sdkValue.GetString() ?? string.Empty : string.Empty;
            channels.Add((int.Parse(match.Groups[1].Value), channel, latestSdk));
        }
    }

    if (channels.Count == 0)
    {
        return [$"| .NET SDK | {verifiedMajor} | unavailable (no channels) | REVIEW | {references} |"];
    }

    var newer = channels.Where(item => item.Major > verifiedMajor).OrderByDescending(item => item.Major).ToList();
    if (newer.Count > 0)
    {
        var latest = newer[0];
        return [$"| .NET SDK | {verifiedMajor} | {latest.Channel} (SDK {latest.LatestSdk}) | REVIEW | {references} |"];
    }

    var current = channels.Where(item => item.Major == verifiedMajor).OrderByDescending(item => item.Major).FirstOrDefault();
    var currentText = current == default ? "unknown" : $"{current.Channel} (SDK {current.LatestSdk})";
    return [$"| .NET SDK | {verifiedMajor} | {currentText} | OK | all references |"];
}

async Task<string> CheckPackageAsync(JsonElement package)
{
    var packageId = package.GetProperty("id").GetString() ?? string.Empty;
    var verifiedMajor = package.GetProperty("verified_major").GetInt32();
    var references = string.Join(", ", References(package));

    var data = await FetchJsonAsync(string.Format(NuGetIndex, packageId.ToLowerInvariant()));
    if (data is null)
    {
        return $"| {packageId} | {verifiedMajor} | unavailable | REVIEW | {references} |";
    }

    var stable = new List<(Version Version, string Text)>();
    foreach (var item in data.RootElement.GetProperty("versions").EnumerateArray())
    {
        var text = item.GetString() ?? string.Empty;
        if (text.Contains('-'))
        {
            continue;
        }

        if (Regex.IsMatch(text, @"^\d+\.\d+\.\d+$") && Version.TryParse(text, out var version))
        {
            stable.Add((version, text));
        }
    }

    if (stable.Count == 0)
    {
        return $"| {packageId} | {verifiedMajor} | unavailable (no stable version) | REVIEW | {references} |";
    }

    var latestVersion = stable.OrderByDescending(item => item.Version).First().Text;
    var latestMajor = int.Parse(latestVersion.Split('.')[0]);
    var status = latestMajor > verifiedMajor ? "REVIEW" : "OK";
    return $"| {packageId} | {verifiedMajor} | {latestVersion} | {status} | {references} |";
}

static string? FindConfig()
{
    foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
    {
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "release-tracking.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    return null;
}
