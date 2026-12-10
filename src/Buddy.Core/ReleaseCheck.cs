using System.Net.Http.Headers;
using System.Text.Json;

namespace Buddy.Core;

/// <summary>A newer release than the running one: its version and its page.</summary>
public sealed record NewRelease(Version Version, string Url);

/// <summary>
/// For a copy installed from a release (not from the sources: those have /aggiorna): asks GitHub, at most once a day,
/// whether a newer release is out. Only the public release list is read; nothing about the user is sent (a generic
/// User-Agent, no token). Turned off with BuddySettings.CheckForUpdates.
/// </summary>
public static class ReleaseCheck
{
    public const string LatestUrl = "https://api.github.com/repos/DennisTurco/Buddy/releases/latest";

    /// <summary>The newer release, or null (same or older, no network, GitHub not answering).</summary>
    public static async Task<NewRelease?> NewerAsync(HttpClient http, Version current, CancellationToken ct = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestUrl);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Buddy", "1"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return Parse(json.RootElement, current);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }

    /// <summary>The release in GitHub's answer when it is newer than <paramref name="current"/> (drafts and pre-releases are not).</summary>
    internal static NewRelease? Parse(JsonElement release, Version current)
    {
        if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True
            || release.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True)
        {
            return null;
        }

        var tag = release.TryGetProperty("tag_name", out var name) ? name.GetString() ?? "" : "";
        var url = release.TryGetProperty("html_url", out var page) ? page.GetString() ?? "" : "";
        return Version.TryParse(tag.TrimStart('v', 'V'), out var version) && Normalize(version) > Normalize(current) && url.Length > 0
            ? new NewRelease(version, url)
            : null;
    }

    /// <summary>1.4 and 1.4.0.0 are the same version.</summary>
    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
}
