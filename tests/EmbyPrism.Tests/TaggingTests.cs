using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Logging;
using NSubstitute;
using Xunit;

namespace EmbyPrism.Tests;

public class TaggingTests
{
    [Fact]
    public async Task ScanAddsOnlyMissingLabelsToMatchingMoviesAndSeries()
    {
        var movie = Item<Movie>("7");
        movie.Genres = new[] { "Drama" };
        movie.Tags = new[] { "Festival" };
        var series = Item<Series>("7"); // Movie and TV IDs overlap.
        var seriesMatch = Item<Series>("8");
        seriesMatch.Tags = new[] { "lgbt" };
        var edition = Item<Movie>("7");
        edition.LockedFields = new[] { MetadataFields.Genres };
        var locked = Item<Movie>("9");
        locked.IsLocked = true;
        BaseItem[] items = { movie, series, seriesMatch, edition, locked, Item<Movie>(null) };
        var ids = Enumerable.Range(1, items.Length).Select(i => (long)i).ToArray();

        var library = Substitute.For<ILibraryManager>();
        library.GetInternalItemIds(Arg.Is<InternalItemsQuery>(q =>
                q.IncludeItemTypes.SequenceEqual(new[] { "Movie", "Series" }) && q.GroupByPresentationUniqueKey == false),
            Arg.Any<CancellationToken>()).Returns(ids);
        library.GetItemById(Arg.Any<long>()).Returns(call => items[call.Arg<long>() - 1]);
        var task = new TagLibraryTask(library, Substitute.For<ILogManager>());

        var paths = new List<string>();
        using var http = Client(request =>
        {
            var path = request.RequestUri.AbsolutePath;
            paths.Add(path);
            Assert.Contains("with_keywords=158718", request.RequestUri.Query);
            Assert.Contains("include_adult=true", request.RequestUri.Query);
            Assert.Contains(path.EndsWith("/movie") ? "include_video=true" : "include_null_first_air_dates=true", request.RequestUri.Query);
            return path switch
            {
                "/3/discover/movie" => Page(1, 1, 1, 7),
                "/3/discover/tv" => Page(1, 1, 1, 8),
                _ => throw new Exception("Unexpected request " + path)
            };
        });
        for (int pass = 0; pass < 2; pass++)
            await task.ScanAsync(new TmdbClient(http, "fixture"), default, new Progress<double>());

        Assert.Equal(new[] { "Festival", "LGBT" }, movie.Tags);
        Assert.Equal(new[] { "Drama", "LGBT" }, movie.Genres);
        Assert.Empty(series.Tags);
        Assert.Empty(series.Genres);
        Assert.Equal(new[] { "lgbt" }, seriesMatch.Tags);
        Assert.Equal(new[] { "LGBT" }, seriesMatch.Genres);
        Assert.Equal(new[] { "LGBT" }, edition.Tags);
        Assert.Empty(edition.Genres);
        Assert.Empty(locked.Tags);
        Assert.Equal(new[] { "/3/discover/movie", "/3/discover/tv", "/3/discover/tv" }, paths);
        library.Received(3).UpdateItem(Arg.Any<BaseItem>(), Arg.Any<BaseItem>(), ItemUpdateType.MetadataEdit);
    }

    [Fact]
    public async Task ExternalLookupRequiresOneResultOfTheRequestedType()
    {
        using var http = Client(r => Json(r.RequestUri.PathAndQuery switch
        {
            "/3/find/tt123?external_source=imdb_id" => """{"movie_results":[{"id":4},{"id":5}],"tv_results":[]}""",
            "/3/find/123?external_source=tvdb_id" => """{"tv_results":[{"id":6}]}""",
            _ => throw new Exception("Unexpected lookup")
        }));
        var tmdb = new TmdbClient(http, "fixture");
        Assert.Equal(0, await tmdb.ResolveExternalIdAsync("movie", "tt123", null, default));
        Assert.Equal(6, await tmdb.ResolveExternalIdAsync("tv", "tt123", "123", default));
    }

    [Fact]
    public async Task ComparesFiveThousandLocalIdsWithThreeDiscoverRequests()
    {
        int requests = 0;
        using var http = Client(r =>
        {
            int page = ++requests;
            Assert.Equal("/3/discover/movie", r.RequestUri.AbsolutePath);
            Assert.EndsWith("&page=" + page, r.RequestUri.Query);
            return page switch
            {
                1 => Page(1, 3, 42, Enumerable.Range(1, 20).ToArray()),
                2 => Page(2, 3, 42, Enumerable.Range(21, 20).ToArray()),
                3 => Page(3, 3, 42, 5000, 5001),
                _ => throw new Exception("Unexpected page")
            };
        });
        var matches = await new TmdbClient(http, "fixture").GetMatchingIdsAsync(
            "movie", Enumerable.Range(1, 5000), default, _ => { });
        Assert.Equal(3, requests);
        Assert.Equal(Enumerable.Range(1, 40).Append(5000), matches.OrderBy(id => id));
    }

    [Fact]
    public async Task StopsPagingWhenAllCandidatesHaveMatched()
    {
        int requests = 0;
        using var http = Client(_ => { requests++; return Page(1, 300, 6000, 23); });
        var tmdb = new TmdbClient(http, "fixture");
        Assert.Empty(await tmdb.GetMatchingIdsAsync("tv", Array.Empty<int>(), default, _ => { }));
        Assert.Equal(new[] { 23 }, await tmdb.GetMatchingIdsAsync("tv", new[] { 23, 23 }, default, _ => { }));
        Assert.Equal(1, requests);
    }

    [Theory]
    [InlineData(300, 6000)] // Fewer outstanding local IDs than pages left.
    [InlineData(1, 4)]      // TMDB reported more results than the final page supplied.
    public async Task OnlyChecksOutstandingIdsWhenDirectLookupsAreNeeded(int pages, int total)
    {
        var paths = new List<string>();
        using var http = Client(r =>
        {
            paths.Add(r.RequestUri.AbsolutePath);
            return r.RequestUri.AbsolutePath switch
            {
                "/3/discover/tv" => Page(1, pages, total, 1, 1, 40),
                "/3/tv/2/keywords" => Json("""{"id":2,"results":[{"id":158718}]}"""),
                "/3/tv/3/keywords" => Json("""{"id":3,"results":[{"id":97,"name":"lgbt"}]}"""),
                _ => throw new Exception("Unexpected lookup")
            };
        });
        var matches = await new TmdbClient(http, "fixture").GetMatchingIdsAsync(
            "tv", new[] { 1, 2, 3, 3 }, default, _ => { });
        Assert.Equal(new[] { 1, 2 }, matches.OrderBy(id => id));
        Assert.Equal(3, paths.Count);
    }

    [Fact]
    public async Task FindsLibraryMatchBeyondTmdbPageLimit()
    {
        int pages = 0, direct = 0;
        using var http = Client(r =>
        {
            if (r.RequestUri.AbsolutePath == "/3/movie/501/keywords")
            {
                direct++;
                return Json("""{"id":501,"keywords":[{"id":158718}]}""");
            }
            Assert.Equal("/3/discover/movie", r.RequestUri.AbsolutePath);
            int page = ++pages;
            Assert.InRange(page, 1, 500);
            Assert.EndsWith("&page=" + page, r.RequestUri.Query);
            return Page(page, 501, 10001, Enumerable.Range(1000 + page * 19, 19).Append(page).ToArray());
        });
        var matches = await new TmdbClient(http, "fixture").GetMatchingIdsAsync(
            "movie", Enumerable.Range(1, 501), default, _ => { });
        Assert.Equal(500, pages);
        Assert.Equal(1, direct);
        Assert.Equal(501, matches.Count);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(200)]
    public async Task InvalidResponsesNeverBecomeMatches(int status)
    {
        using var http = Client(_ => new HttpResponseMessage((HttpStatusCode)status)
            { Content = new StringContent("""{"page":2,"total_pages":2,"total_results":1,"results":[{"id":1}]}""") });
        var tmdb = new TmdbClient(http, "fixture");
        Task<HashSet<int>> Lookup() => tmdb.GetMatchingIdsAsync("movie", new[] { 1 }, default, _ => { });
        if (status == 200 || status == 404)
            await Assert.ThrowsAsync<InvalidDataException>(Lookup);
        else
            await Assert.ThrowsAsync<InvalidOperationException>(Lookup);
    }

    [Fact]
    public async Task RateLimitRetriesAndCancellationInterruptsBackoff()
    {
        int attempts = 0;
        using var http = Client(_ => ++attempts == 1
            ? new HttpResponseMessage((HttpStatusCode)429)
            : Page(1, 0, 0));
        Assert.Empty(await new TmdbClient(http, "fixture").GetMatchingIdsAsync("movie", new[] { 1 }, default, _ => { }));
        Assert.Equal(2, attempts);
        using var cancel = new CancellationTokenSource();
        using var unavailable = Client(_ =>
        {
            cancel.CancelAfter(50);
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new TmdbClient(unavailable, "fixture").GetMatchingIdsAsync("movie", new[] { 1 }, cancel.Token, _ => { }));
    }

    private static T Item<T>(string id) where T : BaseItem, new()
    {
        var item = new T();
        item.MarkTaggedItemsLoaded();
        if (id != null) item.SetProviderId(MetadataProviders.Tmdb, id);
        return item;
    }

    private static HttpResponseMessage Json(string json) =>
        new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };

    private static HttpResponseMessage Page(int page, int totalPages, int totalResults, params int[] ids) =>
        Json(JsonSerializer.Serialize(new { page, total_pages = totalPages, total_results = totalResults, results = ids.Select(id => new { id }) }));

    private static HttpClient Client(Func<HttpRequestMessage, HttpResponseMessage> reply) =>
        new HttpClient(new StubHandler(reply));

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("https", request.RequestUri.Scheme);
            Assert.Equal("api.themoviedb.org", request.RequestUri.Host);
            Assert.Equal("Bearer fixture", request.Headers.Authorization.ToString());
            return Task.FromResult(reply(request));
        }
    }
}
