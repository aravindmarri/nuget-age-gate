using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace NuGetAgeGate;

/// <summary>What nuget.org says about one version. The date is null when the version is unlisted.</summary>
public sealed record PublishInfo(DateTimeOffset? Published);

public interface IPublishDateSource
{
    /// <summary>Returns null when the package or version does not exist on the source.</summary>
    Task<PublishInfo?> FindAsync(string id, string version, CancellationToken cancellation);
}

/// <summary>Reads publish dates from the NuGet V3 package metadata resource.</summary>
public sealed class NuGetOrgClient(HttpClient http, Func<int, TimeSpan>? retryDelay = null) : IPublishDateSource
{
    public const string ServiceIndex = "https://api.nuget.org/v3/index.json";
    const string MetadataResource = "RegistrationsBaseUrl/3.6.0"; // the variant that includes SemVer 2.0.0 packages
    const int Attempts = 3;

    readonly Func<int, TimeSpan> retryDelay = retryDelay ?? (attempt => TimeSpan.FromSeconds(Math.Pow(2, attempt)));
    readonly ConcurrentDictionary<string, Lazy<Task<JsonElement?>>> documents = new();

    public async Task<PublishInfo?> FindAsync(string id, string version, CancellationToken cancellation)
    {
        try
        {
            var baseUrl = await GetMetadataUrlAsync(cancellation);
            var index = await GetAsync(new Uri(baseUrl, $"{id.ToLowerInvariant()}/index.json"), cancellation);
            if (index is null) return null;

            // Newest page first: that is where a recently published version is.
            foreach (var page in index.Value.GetProperty("items").EnumerateArray().Reverse())
            {
                var leaves = page.TryGetProperty("items", out var inline)
                    ? inline
                    : await GetPageAsync(baseUrl, page.GetProperty("@id").GetString()!, cancellation);

                foreach (var leaf in leaves.EnumerateArray())
                {
                    var entry = leaf.GetProperty("catalogEntry");
                    if (SameVersion(entry.GetProperty("version").GetString()!, version))
                        return ToPublishInfo(entry);
                }
            }

            return null;
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException or NullReferenceException or ArgumentNullException)
        {
            throw new GateException($"nuget.org returned unexpected metadata for {id}.", e);
        }
    }

    static PublishInfo ToPublishInfo(JsonElement entry)
    {
        var listed = !entry.TryGetProperty("listed", out var value) || value.GetBoolean();
        var published = entry.GetProperty("published").GetDateTimeOffset();

        // nuget.org sets the date of an unlisted version to the year 1900, so it looks 126 years old.
        return listed && published.Year > 1900 ? new(published) : new(null);
    }

    async Task<Uri> GetMetadataUrlAsync(CancellationToken cancellation)
    {
        var index = await GetAsync(new Uri(ServiceIndex), cancellation)
            ?? throw new GateException("nuget.org service index was not found.");

        foreach (var resource in index.GetProperty("resources").EnumerateArray())
            if (resource.GetProperty("@type").GetString() == MetadataResource)
                return new Uri(resource.GetProperty("@id").GetString()!.TrimEnd('/') + "/");

        throw new GateException($"nuget.org does not list the {MetadataResource} resource.");
    }

    async Task<JsonElement> GetPageAsync(Uri baseUrl, string pageUrl, CancellationToken cancellation)
    {
        var url = new Uri(pageUrl);
        if (url.Scheme != Uri.UriSchemeHttps || url.Host != baseUrl.Host)
            throw new GateException($"Refusing to follow a metadata link to {url.Host}.");

        var page = await GetAsync(url, cancellation) ?? throw new GateException($"Metadata page not found: {url}");
        return page.GetProperty("items");
    }

    // Two versions of the same package share an index, so every document is downloaded once.
    Task<JsonElement?> GetAsync(Uri url, CancellationToken cancellation) =>
        documents.GetOrAdd(url.AbsoluteUri, _ => new(() => DownloadAsync(url, cancellation))).Value;

    async Task<JsonElement?> DownloadAsync(Uri url, CancellationToken cancellation)
    {
        for (var attempt = 1; ; attempt++)
        {
            string problem;
            try
            {
                using var response = await http.GetAsync(url, cancellation);
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                if (response.IsSuccessStatusCode)
                    return await response.Content.ReadFromJsonAsync<JsonElement>(cancellation);

                problem = $"HTTP {(int)response.StatusCode}";
                if (response.StatusCode != HttpStatusCode.TooManyRequests && (int)response.StatusCode < 500)
                    throw new GateException($"{url} returned {problem}.");
            }
            catch (Exception e) when (e is HttpRequestException or JsonException or IOException ||
                                      (e is TaskCanceledException && !cancellation.IsCancellationRequested))
            {
                problem = e.Message;
            }

            if (attempt == Attempts)
                throw new GateException($"{url} failed {Attempts} times. Last problem: {problem}");

            await Task.Delay(retryDelay(attempt), cancellation);
        }
    }

    // Build metadata (+abc) is not part of a version's identity on nuget.org.
    static bool SameVersion(string left, string right) =>
        left.Split('+')[0].Equals(right.Split('+')[0], StringComparison.OrdinalIgnoreCase);
}
