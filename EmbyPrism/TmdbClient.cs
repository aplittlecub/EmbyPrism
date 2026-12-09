using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Threading.Tasks;

namespace EmbyPrism;

internal sealed class TmdbClient
{
    private const int KeywordId = 158718;
    private const int MaxAttempts = 3;
    private readonly HttpClient http;
    private readonly AuthenticationHeaderValue authorization;
    private readonly Dictionary<(string Type, string Source, string Id), int> externalIds = new();

    internal TmdbClient(HttpClient http, string token)
    {
        this.http = http;
        if (token.Any(char.IsWhiteSpace))
            throw new InvalidOperationException("Paste the TMDB API Read Access Token alone in EmbyPrism settings.");
        authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    internal async Task<int> ResolveExternalIdAsync(string type, string imdbId, string tvdbId, CancellationToken ct)
    {
        int tmdbId = 0;
        if (!string.IsNullOrEmpty(imdbId))
            tmdbId = await FindAsync(type, imdbId, "imdb_id", ct).ConfigureAwait(false);
        if (tmdbId <= 0 && type == "tv" && !string.IsNullOrEmpty(tvdbId))
            tmdbId = await FindAsync(type, tvdbId, "tvdb_id", ct).ConfigureAwait(false);
        return tmdbId;
    }

    internal async Task<HashSet<int>> GetMatchingIdsAsync(string type, IEnumerable<int> libraryIds,
        CancellationToken ct, Action<double> reportProgress)
    {
        var remaining = new HashSet<int>(libraryIds);
        var matched = new HashSet<int>();
        var seen = new HashSet<int>();
        var filters = type == "movie" ? "&include_video=true" : "&include_null_first_air_dates=true";
        var path = $"discover/{type}?with_keywords={KeywordId}&include_adult=true{filters}&page=";
        double completed = 0;
        for (int page = 1; remaining.Count > 0; page++)
        {
            ct.ThrowIfCancellationRequested();
            var result = await GetAsync<DiscoverPage>(path + page.ToString(CultureInfo.InvariantCulture), ct)
                .ConfigureAwait(false);
            if (result?.Results == null || result.Page != page || result.TotalPages < 0 || result.TotalResults < 0)
                throw new InvalidDataException("TMDB returned an invalid Discover page for " + type + ".");

            foreach (var entry in result.Results)
            {
                seen.Add(entry.Id);
                if (remaining.Remove(entry.Id))
                    matched.Add(entry.Id);
            }
            if (remaining.Count == 0 || (page >= result.TotalPages && seen.Count >= result.TotalResults))
                break;

            // If the catalogue is truncated, or only a few local IDs remain, check them directly.
            int pagesLeft = result.TotalPages - page;
            double pageFraction = (double)page / Math.Max(result.TotalPages, page + 1);
            completed = Math.Max(completed, pageFraction);
            reportProgress(completed);
            if (page >= 500 || pagesLeft <= 0 || remaining.Count < pagesLeft)
            {
                int checkedIds = 0;
                foreach (var id in remaining)
                {
                    ct.ThrowIfCancellationRequested();
                    if (await HasKeywordAsync(type, id, ct).ConfigureAwait(false))
                        matched.Add(id);
                    reportProgress(completed + (1 - completed) * ++checkedIds / remaining.Count);
                }
                break;
            }
        }
        reportProgress(1);
        return matched;
    }

    private async Task<bool> HasKeywordAsync(string type, int tmdbId, CancellationToken ct)
    {
        var path = type + "/" + tmdbId.ToString(CultureInfo.InvariantCulture) + "/keywords";
        var response = await GetAsync<KeywordResponse>(path, ct).ConfigureAwait(false);
        if (response == null) // Deleted or unknown TMDB entry.
            return false;
        var keywords = type == "movie" ? response.Keywords : response.Results;
        if (keywords == null || response.Id != tmdbId)
            throw new InvalidDataException("TMDB returned an unexpected keyword response for " + path);

        return keywords.Any(k => k.Id == KeywordId);
    }

    private async Task<int> FindAsync(string type, string id, string source, CancellationToken ct)
    {
        var key = (type, source, id);
        if (externalIds.TryGetValue(key, out var resolved))
            return resolved;
        var response = await GetAsync<FindResponse>(
            "find/" + Uri.EscapeDataString(id) + "?external_source=" + source, ct).ConfigureAwait(false);
        var results = type == "movie" ? response?.Movies : response?.Series;
        if (response != null && results == null)
            throw new InvalidDataException("TMDB returned an unexpected external ID response.");
        resolved = results?.Length == 1 ? results[0].Id : 0;
        externalIds.Add(key, resolved);
        return resolved;
    }

    private async Task<T> GetAsync<T>(string path, CancellationToken ct) where T : class
    {
        for (int attempt = 1; ; attempt++)
        {
            var delay = TimeSpan.FromSeconds(attempt);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.themoviedb.org/3/" + path);
                request.Headers.Authorization = authorization;
                using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotFound)
                    return null;
                if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                    throw new InvalidOperationException("TMDB rejected access. Check the API Read Access Token in EmbyPrism settings.");
                if (response.IsSuccessStatusCode)
                {
                    using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                    return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream)
                        ?? throw new InvalidDataException("TMDB returned an empty response.");
                }
                var status = (int)response.StatusCode;
                if (attempt == MaxAttempts || (status != 429 && status < 500))
                    throw new InvalidOperationException($"TMDB returned HTTP {status} for {path}. Run the task again later.");

                var retry = response.Headers.RetryAfter;
                var wait = retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow);
                if (wait > TimeSpan.FromMinutes(2))
                    throw new InvalidOperationException($"TMDB requested a wait of {wait}. Run the task again after that interval.");
                if (wait > delay)
                    delay = wait.Value;
            }
            catch (HttpRequestException) when (attempt < MaxAttempts) { }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                if (attempt == MaxAttempts)
                    throw new TimeoutException("TMDB timed out. Run the task again later.", ex);
            }

            await Task.Delay(delay, ct).ConfigureAwait(false);
        }
    }

    [DataContract]
    private sealed class DiscoverPage
    {
        [DataMember(Name = "page", IsRequired = true)] public int Page { get; set; }
        [DataMember(Name = "total_pages", IsRequired = true)] public int TotalPages { get; set; }
        [DataMember(Name = "total_results", IsRequired = true)] public int TotalResults { get; set; }
        [DataMember(Name = "results", IsRequired = true)] public Entry[] Results { get; set; }
    }

    [DataContract]
    private sealed class Entry
    {
        [DataMember(Name = "id", IsRequired = true)] public int Id { get; set; }
    }

    [DataContract]
    private sealed class KeywordResponse
    {
        [DataMember(Name = "id", IsRequired = true)] public int Id { get; set; }
        [DataMember(Name = "keywords")] public Entry[] Keywords { get; set; }
        [DataMember(Name = "results")] public Entry[] Results { get; set; }
    }

    [DataContract]
    private sealed class FindResponse
    {
        [DataMember(Name = "movie_results")] public Entry[] Movies { get; set; }
        [DataMember(Name = "tv_results")] public Entry[] Series { get; set; }
    }
}
