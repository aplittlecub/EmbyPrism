using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Tasks;

namespace EmbyPrism;

public sealed class TagLibraryTask : IScheduledTask
{
    private const string Label = "LGBT";
    private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    private readonly ILibraryManager library;
    private readonly ILogger log;

    public TagLibraryTask(ILibraryManager library, ILogManager logs)
    {
        this.library = library;
        log = logs.GetLogger("EmbyPrism");
    }

    public string Name => "Apply LGBT tag and genre";
    public string Key => "EmbyPrism.ApplyLgbtMetadata";
    public string Description => "Check movies and series against TMDB and add missing LGBT labels.";
    public string Category => "EmbyPrism";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo { Type = TaskTriggerInfo.TriggerDaily, TimeOfDayTicks = TimeSpan.FromHours(3).Ticks };
    }

    public Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
    {
        var token = Plugin.Instance.Configuration.ApiReadAccessToken?.Trim();
        if (string.IsNullOrEmpty(token))
            throw new InvalidOperationException("Save your TMDB API Read Access Token in the EmbyPrism settings before running this task.");
        return ScanAsync(new TmdbClient(Http, token), cancellationToken, progress);
    }

    internal async Task ScanAsync(TmdbClient tmdb, CancellationToken ct, IProgress<double> progress)
    {
        var ids = library.GetInternalItemIds(new InternalItemsQuery
        {
            Recursive = true,
            IncludeItemTypes = new[] { nameof(Movie), nameof(Series) },
            HasExtraType = false,
            GroupByPresentationUniqueKey = false
        }, ct);

        int updated = 0, unresolved = 0, failedSaves = 0;
        var candidates = new List<(long EmbyId, string Type, int TmdbId)>();
        progress.Report(0);
        for (int i = 0; i < ids.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = library.GetItemById(ids[i]);
            var type = MediaType(item);
            if (type != null && NeedsLabels(item))
            {
                var tmdbId = await ResolveIdAsync(item, type, tmdb, ct).ConfigureAwait(false);
                if (tmdbId > 0)
                    candidates.Add((ids[i], type, tmdbId));
                else
                    unresolved++;
            }
            progress.Report(20.0 * (i + 1) / ids.Length);
        }

        var matches = new HashSet<(string Type, int Id)>();
        var groups = candidates.ToLookup(c => c.Type);
        int completedGroups = 0;
        foreach (var group in groups)
        {
            var matchedIds = await tmdb.GetMatchingIdsAsync(group.Key, group.Select(c => c.TmdbId), ct,
                fraction => progress.Report(20 + 60 * (completedGroups + fraction) / groups.Count)).ConfigureAwait(false);
            foreach (var id in matchedIds)
                matches.Add((group.Key, id));
            completedGroups++;
        }

        for (int i = 0; i < candidates.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var candidate = candidates[i];
            if (matches.Contains((candidate.Type, candidate.TmdbId)))
            {
                // Re-read after the network requests in case Emby reidentified, edited or removed the item.
                var item = library.GetItemById(candidate.EmbyId);
                if (MediaType(item) == candidate.Type &&
                    await ResolveIdAsync(item, candidate.Type, tmdb, ct).ConfigureAwait(false) == candidate.TmdbId)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if (ApplyLabels(item))
                            updated++;
                    }
                    catch (Exception ex) when (!(ex is OperationCanceledException))
                    {
                        failedSaves++;
                        log.ErrorException("Could not update Emby item {0}.", ex, candidate.EmbyId);
                    }
                }
            }
            progress.Report(80 + 20.0 * (i + 1) / candidates.Count);
        }
        progress.Report(100);
        log.Info("EmbyPrism examined {0} items, updated {1}, could not identify {2} on TMDB and failed to save {3}.",
            ids.Length, updated, unresolved, failedSaves);
        if (failedSaves > 0)
            throw new InvalidOperationException($"Could not save {failedSaves} items. See the Emby server log for their IDs.");
    }

    private static string MediaType(BaseItem item) => item is Movie ? "movie" : item is Series ? "tv" : null;

    private static Task<int> ResolveIdAsync(BaseItem item, string type, TmdbClient tmdb, CancellationToken ct)
    {
        if (int.TryParse(item.GetProviderId(MetadataProviders.Tmdb), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
            return Task.FromResult(id);
        return tmdb.ResolveExternalIdAsync(type, item.GetProviderId(MetadataProviders.Imdb), item.GetProviderId(MetadataProviders.Tvdb), ct);
    }

    private static bool NeedsLabel(BaseItem item, MetadataFields field, LinkedItemInfo[] entries)
    {
        return !item.IsFieldLocked(field) && !entries.Any(e => string.Equals(e.Name, Label, StringComparison.OrdinalIgnoreCase));
    }

    private static bool NeedsLabels(BaseItem item)
    {
        return !item.IsLocked && (NeedsLabel(item, MetadataFields.Tags, item.TagItems) ||
            NeedsLabel(item, MetadataFields.Genres, item.GenreItems));
    }

    private bool ApplyLabels(BaseItem item)
    {
        if (item.IsLocked)
            return false;
        var tags = item.TagItems;
        var genres = item.GenreItems;
        var addTag = NeedsLabel(item, MetadataFields.Tags, tags);
        var addGenre = NeedsLabel(item, MetadataFields.Genres, genres);
        if (!addTag && !addGenre)
            return false;

        if (addTag)
            item.TagItems = BaseItem.AddLinkedItem(tags, Label);
        if (addGenre)
            item.GenreItems = BaseItem.AddLinkedItem(genres, Label);
        try
        {
            library.UpdateItem(item, item.GetParent(), ItemUpdateType.MetadataEdit);
        }
        catch
        {
            if (addTag) item.TagItems = tags;
            if (addGenre) item.GenreItems = genres;
            throw;
        }
        return true;
    }
}
