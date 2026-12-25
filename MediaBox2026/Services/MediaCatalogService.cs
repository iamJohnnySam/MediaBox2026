using MediaBox2026.Models;
using Microsoft.Extensions.Options;

namespace MediaBox2026.Services;

public class MediaCatalogService(
    MediaDatabase db,
    IHttpClientFactory httpFactory,
    IOptionsMonitor<MediaBoxSettings> settings,
    MediaBoxState state,
    ITelegramNotifier telegram,
    JellyfinClient jellyfin,
    ILogger<MediaCatalogService> logger)
{
    private readonly SemaphoreSlim _scanLock = new(1, 1);
    private FileNameParser.YearFormat _preferredYearFormat = FileNameParser.YearFormat.Parentheses;

    public async Task ScanAllAsync(CancellationToken ct = default)
    {
        if (!await _scanLock.WaitAsync(0, ct)) return;
        try
        {
            var startTime = DateTime.Now;
            logger.LogInformation("🚀 Starting full media scan at {Time}...", startTime.ToString("HH:mm:ss"));

            logger.LogInformation("Step 1/3: Scanning TV shows...");
            var episodesChanged = ScanTvShows();

            logger.LogInformation("Step 2/3: Scanning movies...");
            ScanMovies();

            logger.LogInformation("Step 3/3: Scanning YouTube videos...");
            ScanYouTube();

            PruneVanishedFolders();

            state.LastMediaScan = DateTime.Now;
            state.TvShowCount = db.TvShows.Count();
            state.MovieCount = db.Movies.Count();
            state.YouTubeCount = db.YouTubeVideos.Count();
            state.WatchlistCount = db.Watchlist.Count(w => w.Status == WatchlistStatus.Pending);

            var totalEpisodes = db.TvShows.FindAll().Sum(s => s.Episodes.Count);

            state.NotifyChange();

            var scanDuration = (DateTime.Now - startTime).TotalSeconds;
            logger.LogInformation("✅ Media scan complete in {Duration:F1}s. TV Shows: {Tv} ({Episodes} episodes), Movies: {Mov}, YouTube: {Yt}",
                scanDuration, state.TvShowCount, totalEpisodes, state.MovieCount, state.YouTubeCount);

            logger.LogInformation("🔍 Starting duplicate detection...");
            await DetectAndNotifyDuplicateFolders(ct);

            logger.LogInformation("📅 Starting year fixing process...");
            await FixFoldersWithoutYears(ct);

            // Files renamed or moved by hand are invisible to Jellyfin until something tells it
            // to look — it keeps serving the old paths. This scan is the moment we know the
            // episodes on disk changed, and JellyfinClient has its own 10-minute cooldown, so a
            // quiet scan that found nothing new triggers nothing.
            if (episodesChanged)
            {
                logger.LogInformation("📚 Episodes on disk changed — asking Jellyfin to rescan");
                await jellyfin.TriggerLibraryScanAsync(ct);
            }

            var totalDuration = (DateTime.Now - startTime).TotalSeconds;
            logger.LogInformation("🎉 All scan operations complete in {Duration:F1}s", totalDuration);
        }
        finally
        {
            _scanLock.Release();
        }
    }

    private async Task FixFoldersWithoutYears(CancellationToken ct)
    {
        try
        {
            var tvShowsPath = settings.CurrentValue.TvShowsPath;
            if (!Directory.Exists(tvShowsPath)) return;

            DetectPreferredYearFormat(tvShowsPath);

            var allShows = db.TvShows.FindAll().ToList();
            var showsWithYears = allShows.Where(s => s.Year.HasValue).ToList();
            var showsWithoutYears = allShows.Where(s => !s.Year.HasValue).ToList();

            logger.LogInformation("📊 Library status: {WithYears} shows have years, {WithoutYears} shows need year lookup", 
                showsWithYears.Count, showsWithoutYears.Count);

            if (showsWithoutYears.Count == 0)
            {
                logger.LogInformation("✅ All TV show folders already have years");
                await StandardizeYearFormats(tvShowsPath, ct);
                return;
            }

            logger.LogInformation("🔍 Looking up years for {Count} shows via TVMaze API (shows without year in folder name)...", 
                showsWithoutYears.Count);

            var processed = 0;
            var successful = 0;

            foreach (var show in showsWithoutYears)
            {
                try
                {
                    processed++;
                    var startTime = DateTime.Now;

                    logger.LogInformation("🌐 API lookup [{Processed}/{Total}]: {Show}", 
                        processed, showsWithoutYears.Count, show.Name);

                    var year = await LookupTvShowYearAsync(show.Name, ct);

                    var apiDuration = (DateTime.Now - startTime).TotalMilliseconds;

                    if (!year.HasValue)
                    {
                        logger.LogWarning("⚠️ No year found ({Duration:F0}ms): {Show}", apiDuration, show.Name);
                        continue;
                    }

                    logger.LogInformation("✅ Found year {Year} ({Duration:F0}ms): {Show}", year.Value, apiDuration, show.Name);

                    var currentFolder = show.FolderPath;
                    var folderName = Path.GetFileName(currentFolder);
                    var newFolderName = FileNameParser.BuildFolderName(show.Name, year, _preferredYearFormat);
                    var newFolderPath = Path.Combine(tvShowsPath, newFolderName);

                    if (Directory.Exists(newFolderPath))
                    {
                        logger.LogWarning("Target folder already exists, skipping: {Show} -> {NewFolder}", show.Name, newFolderName);
                        continue;
                    }

                    Directory.Move(currentFolder, newFolderPath);
                    show.Year = year;
                    show.FolderPath = newFolderPath;
                    db.TvShows.Update(show);
                    successful++;

                    logger.LogInformation("📁 [{Successful}/{Total}] Renamed: {Old} -> {New}", 
                        successful, showsWithoutYears.Count, folderName, newFolderName);
                    await telegram.SendMessageAsync($"📁 Added year to folder: `{folderName}` → `{newFolderName}`", ct);

                    if (processed < showsWithoutYears.Count)
                    {
                        await Task.Delay(250, ct);
                    }
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Failed to fix folder for: {Show}", show.Name);
                }
            }

            logger.LogInformation("✅ Year lookup complete: {Successful} successful, {Failed} failed out of {Total}", 
                successful, showsWithoutYears.Count - successful, showsWithoutYears.Count);

            await StandardizeYearFormats(tvShowsPath, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error fixing folders without years");
        }
    }

    private void DetectPreferredYearFormat(string tvShowsPath)
    {
        var folders = Directory.GetDirectories(tvShowsPath);
        var formatCounts = new Dictionary<FileNameParser.YearFormat, int>
        {
            [FileNameParser.YearFormat.Parentheses] = 0,
            [FileNameParser.YearFormat.Brackets] = 0,
            [FileNameParser.YearFormat.Space] = 0
        };

        foreach (var folder in folders)
        {
            var folderName = Path.GetFileName(folder);

            if (System.Text.RegularExpressions.Regex.IsMatch(folderName, @"\((?:19|20)\d{2}\)"))
                formatCounts[FileNameParser.YearFormat.Parentheses]++;
            else if (System.Text.RegularExpressions.Regex.IsMatch(folderName, @"\[(?:19|20)\d{2}\]"))
                formatCounts[FileNameParser.YearFormat.Brackets]++;
            else if (System.Text.RegularExpressions.Regex.IsMatch(folderName, @"\s(?:19|20)\d{2}$"))
                formatCounts[FileNameParser.YearFormat.Space]++;
        }

        // Always use parentheses format for consistency
        _preferredYearFormat = FileNameParser.YearFormat.Parentheses;

        logger.LogInformation("Using standard year format: Name (Year) - Current library has {Parentheses} parentheses, {Brackets} brackets, {Space} space format folders",
            formatCounts[FileNameParser.YearFormat.Parentheses], 
            formatCounts[FileNameParser.YearFormat.Brackets], 
            formatCounts[FileNameParser.YearFormat.Space]);
    }

    private async Task StandardizeYearFormats(string tvShowsPath, CancellationToken ct)
    {
        try
        {
            logger.LogInformation("📐 Checking for inconsistent year formats...");

            var shows = db.TvShows.FindAll().Where(s => s.Year.HasValue).ToList();
            var needsStandardization = shows
                .Where(s => Path.GetFileName(s.FolderPath) != FileNameParser.BuildFolderName(s.Name, s.Year, _preferredYearFormat))
                .ToList();

            if (needsStandardization.Count == 0)
            {
                logger.LogInformation("✅ All folders already use consistent year format");
                return;
            }

            logger.LogInformation("Found {Count} folders with inconsistent year format, standardizing...", needsStandardization.Count);

            var renamed = 0;
            var processed = 0;

            foreach (var show in needsStandardization)
            {
                processed++;
                var currentFolder = show.FolderPath;
                var currentFolderName = Path.GetFileName(currentFolder);
                var expectedFolderName = FileNameParser.BuildFolderName(show.Name, show.Year, _preferredYearFormat);

                var (parsedName, parsedYear) = FileNameParser.ParseFolderName(currentFolderName);
                if (!parsedYear.HasValue || parsedYear != show.Year)
                {
                    logger.LogDebug("Skipping {Folder} - year mismatch or not parseable", currentFolderName);
                    continue;
                }

                var newFolderPath = Path.Combine(tvShowsPath, expectedFolderName);
                if (Directory.Exists(newFolderPath))
                {
                    logger.LogWarning("Cannot standardize format, target folder exists: {Current} -> {Expected}", 
                        currentFolderName, expectedFolderName);
                    continue;
                }

                try
                {
                    logger.LogInformation("Standardizing format ({Processed}/{Total}): {Old} -> {New}", 
                        processed, needsStandardization.Count, currentFolderName, expectedFolderName);

                    Directory.Move(currentFolder, newFolderPath);
                    show.FolderPath = newFolderPath;
                    db.TvShows.Update(show);
                    renamed++;

                    logger.LogInformation("✅ [{Renamed}/{Total}] Standardized: {FolderName}", 
                        renamed, needsStandardization.Count, expectedFolderName);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Failed to standardize folder: {Folder}", currentFolderName);
                }
            }

            if (renamed > 0)
            {
                logger.LogInformation("✅ Standardized {Count} folder name(s) to consistent year format", renamed);
                await telegram.SendMessageAsync($"📐 Standardized {renamed} folder(s) to use consistent year format", ct);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error standardizing year formats");
        }
    }

    /// <summary>Scans the TV library. Returns true when any show's episodes changed on disk.</summary>
    private bool ScanTvShows()
    {
        var path = settings.CurrentValue.TvShowsPath;
        if (!Directory.Exists(path)) return false;

        var directories = Directory.GetDirectories(path);
        var totalDirs = directories.Length;
        var processed = 0;
        var episodesChanged = false;

        // Tombstoning is deferred to the end of the scan. An episode missing from the folder it
        // used to be in has not necessarily gone: it may have been moved to the show it actually
        // belongs to, and deciding that needs every filename in the library, not just this
        // folder's. Splitting Planet Sheen out of Jimmy Neutron wrote 18 tombstones that way,
        // each one telling the RSS monitor never to fetch an episode that was merely relocated.
        var allFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pendingTombstones = new List<(TvShow Show, Dictionary<(int, int), string> Previous)>();

        logger.LogInformation("📺 Scanning {Count} TV show folders...", totalDirs);

        foreach (var dir in directories)
        {
            try
            {
                processed++;
                var folderName = Path.GetFileName(dir);

                if (processed % 10 == 0 || processed == totalDirs)
                {
                    logger.LogInformation("Progress: {Processed}/{Total} folders scanned ({Percent}%)", 
                        processed, totalDirs, (processed * 100 / totalDirs));
                }

                var (name, year) = FileNameParser.ParseFolderName(folderName);

                var show = db.TvShows.FindOne(s => s.FolderPath == dir);
                if (show != null && show.Id == 0)
                {
                    db.TvShows.DeleteMany(s => s.FolderPath == dir);
                    show = null;
                }
                var isNew = show == null;
                show ??= new TvShow { FolderPath = dir, Episodes = [] };

                show.Name = name;
                show.Year = year;
                show.LastScanned = DateTime.UtcNow;

                var previousEpisodes = show.Episodes
                    .GroupBy(e => (e.Season, e.Episode))
                    .ToDictionary(g => g.Key, g => g.First().FileName);
                show.Episodes.Clear();

                logger.LogDebug("Scanning files in: {Folder}", folderName);
                var files = Directory.GetFiles(dir, "*.*", SearchOption.AllDirectories)
                    .Where(f => FileNameParser.IsMediaFile(f) || FileNameParser.IsSubtitleFile(f));

                var fileCount = 0;
                foreach (var file in files)
                {
                    fileCount++;
                    allFileNames.Add(Path.GetFileName(file));
                    var parsed = FileNameParser.Parse(Path.GetFileName(file));
                    if (parsed.Season.HasValue && parsed.Episode.HasValue)
                    {
                        // A paired release ("S13E01E02") is ONE file holding two aired episodes.
                        // Record a row per episode: HasEpisode answers one number at a time, so
                        // without the second row the RSS monitor reads E02 as missing and fetches
                        // the very same file again under whatever numbering the tracker used.
                        for (var ep = parsed.Episode.Value; ep <= (parsed.EpisodeEnd ?? parsed.Episode.Value); ep++)
                        {
                            show.Episodes.Add(new EpisodeInfo
                            {
                                Season = parsed.Season.Value,
                                Episode = ep,
                                FileName = Path.GetFileName(file)
                            });
                        }
                    }
                }

                if (fileCount > 100)
                {
                    logger.LogDebug("Scanned {Count} files in: {Folder}", fileCount, folderName);
                }

                if (show.Episodes.Count > 0)
                {
                    show.LatestSeason = show.Episodes.Max(e => e.Season);
                    show.LatestEpisode = show.Episodes
                        .Where(e => e.Season == show.LatestSeason)
                        .Max(e => e.Episode);
                    logger.LogDebug("Scanned {Show}: {EpisodeCount} episodes (Latest: S{Season}E{Episode})",
                        show.Name, show.Episodes.Count, show.LatestSeason, show.LatestEpisode);
                }
                else
                {
                    logger.LogDebug("Scanned {Show}: No episodes found", show.Name);
                }

                if (isNew || !previousEpisodes.Keys.ToHashSet().SetEquals(show.Episodes.Select(e => (e.Season, e.Episode))))
                    episodesChanged = true;

                pendingTombstones.Add((show, previousEpisodes));

                if (isNew)
                    db.TvShows.Insert(show);
                else
                    db.TvShows.Update(show);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error scanning TV show folder: {Dir}", dir);
            }
        }

        foreach (var (show, previous) in pendingTombstones)
            TombstoneRemovedEpisodes(show, previous, allFileNames);

        logger.LogInformation("✅ Completed scanning {Total} TV show folders", totalDirs);
        return episodesChanged;
    }

    /// <summary>
    /// An episode present at the last scan but gone now was watched and deleted — not
    /// "never downloaded". Record it in DispatchedEpisodes so the RSS monitor's dedupe
    /// (RssFeedMonitorService: `db.DispatchedEpisodes.Exists(...)`) suppresses a later
    /// REPACK re-post of the same episode, which HasEpisode can no longer catch.
    /// </summary>
    private void TombstoneRemovedEpisodes(
        TvShow show,
        Dictionary<(int Season, int Episode), string> previousEpisodes,
        HashSet<string> allFileNamesInLibrary)
    {
        // ponytail: a folder that scanned to zero episodes is ambiguous (mid-move, bad
        // permissions, transient mount glitch) and would tombstone the whole show, so skip
        // it. A fully-deleted folder is already covered — ScanTvShows only walks directories
        // that exist, so its stale TvShows row survives and HasEpisode keeps returning true.
        if (show.Episodes.Count == 0) return;

        var (gone, moved) = ClassifyRemovedEpisodes(
            previousEpisodes,
            show.Episodes.Select(e => (e.Season, e.Episode)),
            allFileNamesInLibrary);

        foreach (var ((season, episode), fileName) in moved)
            logger.LogInformation("↪️ Episode moved elsewhere in the library, not tombstoned: {Show} S{Season}E{Episode} ({File})",
                show.Name, season, episode, fileName);

        foreach (var (season, episode) in gone)
        {

            // ponytail: exact name match, same as the RSS monitor's own dispatched lookup —
            // fuzzy matching here would only help if the two ever disagree, which they don't
            // today (both names come out of FileNameParser).
            if (db.DispatchedEpisodes.Exists(d =>
                d.ShowName == show.Name && d.Season == season && d.Episode == episode))
                continue;

            db.DispatchedEpisodes.Insert(new DispatchedEpisode
            {
                ShowName = show.Name,
                Season = season,
                Episode = episode,
                DispatchedDate = DateTime.UtcNow
            });

            logger.LogInformation("🪦 Episode deleted from disk, tombstoned so it won't re-download: {Show} S{Season}E{Episode}",
                show.Name, season, episode);
        }
    }

    /// <summary>
    /// Splits the episodes a show no longer has into the ones genuinely gone from disk and the
    /// ones whose file is still in the library under some other show. Only the first kind is a
    /// deletion; the second is a reorganisation, and tombstoning it would stop the show it left
    /// from ever filling the gap. Pure so the distinction can be checked without a library.
    /// </summary>
    public static (List<(int Season, int Episode)> Gone,
                  List<((int Season, int Episode) Key, string FileName)> Moved)
        ClassifyRemovedEpisodes(
            Dictionary<(int Season, int Episode), string> previousEpisodes,
            IEnumerable<(int Season, int Episode)> currentEpisodes,
            HashSet<string> allFileNamesInLibrary)
    {
        var stillHere = currentEpisodes.ToHashSet();
        var gone = new List<(int, int)>();
        var moved = new List<((int, int), string)>();

        foreach (var kv in previousEpisodes)
        {
            if (stillHere.Contains(kv.Key))
                continue;

            if (!string.IsNullOrEmpty(kv.Value) && allFileNamesInLibrary.Contains(kv.Value))
                moved.Add((kv.Key, kv.Value));
            else
                gone.Add(kv.Key);
        }

        return (gone, moved);
    }

    /// <summary>
    /// Drops rows whose folder is no longer on disk. The scans only ever insert or update, so a title
    /// deleted by hand stayed in the library forever — showing a card for media that isn't there, which
    /// can never have cover art because there is no folder to hold it.
    ///
    /// <b>The root check is load-bearing.</b> /molecule is a mounted volume: if it is unmounted or the
    /// share is down, every configured path reads as missing and an unguarded prune would empty the
    /// whole library in one pass. A missing root means "cannot tell", not "nothing exists", so it skips.
    /// </summary>
    private void PruneVanishedFolders()
    {
        var tv = settings.CurrentValue.TvShowsPath;
        var movies = settings.CurrentValue.MoviesPath;

        if (Directory.Exists(tv))
        {
            var gone = db.TvShows.FindAll().Where(s => !Directory.Exists(s.FolderPath)).ToList();
            foreach (var show in gone)
            {
                logger.LogInformation("🗑️ Removing TV show whose folder is gone: {Name} ({Path})", show.Name, show.FolderPath);
                db.TvShows.DeleteMany(s => s.Id == show.Id);
            }
            if (gone.Count > 0) state.AddActivity($"Pruned {gone.Count} missing TV show(s) from the library");
        }
        else
        {
            logger.LogWarning("Skipping TV prune: {Path} is not reachable (unmounted?)", tv);
        }

        if (Directory.Exists(movies))
        {
            var gone = db.Movies.FindAll().Where(m => !Directory.Exists(m.FolderPath)).ToList();
            foreach (var movie in gone)
            {
                logger.LogInformation("🗑️ Removing movie whose folder is gone: {Name} ({Path})", movie.Name, movie.FolderPath);
                db.Movies.DeleteMany(m => m.Id == movie.Id);
            }
            if (gone.Count > 0) state.AddActivity($"Pruned {gone.Count} missing movie(s) from the library");
        }
        else
        {
            logger.LogWarning("Skipping movie prune: {Path} is not reachable (unmounted?)", movies);
        }
    }

    private void ScanMovies()
    {
        var path = settings.CurrentValue.MoviesPath;
        if (!Directory.Exists(path)) return;

        foreach (var dir in Directory.GetDirectories(path))
        {
            try
            {
                var folderName = Path.GetFileName(dir);
                var (name, year) = FileNameParser.ParseFolderName(folderName);

                var mediaFile = Directory.GetFiles(dir, "*.*", SearchOption.AllDirectories)
                    .FirstOrDefault(f => FileNameParser.IsMediaFile(f));

                if (mediaFile == null) continue;

                var movie = db.Movies.FindOne(m => m.FolderPath == dir);
                if (movie != null && movie.Id == 0)
                {
                    db.Movies.DeleteMany(m => m.FolderPath == dir);
                    movie = null;
                }
                if (movie == null)
                {
                    db.Movies.Insert(new Movie
                    {
                        Name = name,
                        Year = year,
                        FolderPath = dir,
                        FileName = Path.GetFileName(mediaFile),
                        LastScanned = DateTime.UtcNow
                    });
                }
                else
                {
                    movie.Name = name;
                    movie.Year = year;
                    movie.FileName = Path.GetFileName(mediaFile);
                    movie.LastScanned = DateTime.UtcNow;
                    db.Movies.Update(movie);
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error scanning movie folder: {Dir}", dir);
            }
        }
    }

    private void ScanYouTube()
    {
        var path = settings.CurrentValue.YouTubePath;
        if (!Directory.Exists(path)) return;

        foreach (var uploaderDir in Directory.GetDirectories(path))
        {
            var uploader = Path.GetFileName(uploaderDir);
            foreach (var file in Directory.GetFiles(uploaderDir, "*.*", SearchOption.AllDirectories))
            {
                try
                {
                    if (!FileNameParser.IsMediaFile(file)) continue;

                    var fileName = Path.GetFileName(file);
                    var existing = db.YouTubeVideos.FindOne(v => v.FilePath == file);
                    if (existing != null) continue;

                    db.YouTubeVideos.Insert(new YouTubeVideo
                    {
                        Uploader = uploader,
                        Title = Path.GetFileNameWithoutExtension(fileName),
                        FileName = fileName,
                        FilePath = file,
                        CatalogedDate = DateTime.UtcNow
                    });
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Error scanning YouTube file: {File}", file);
                }
            }
        }
    }

    /// <summary>Same-show lookup used by the episode checks: fuzzy on name, year preferred.</summary>
    private TvShow? MatchShowForEpisode(string showName, int? year)
    {
        return PickByYear(RankForEpisode(db.TvShows.FindAll(), showName), year);
    }

    /// <summary>
    /// Same-show rows, best name first. Name before seasons: ranking on LatestSeason alone let
    /// "Friends" (10 seasons, a 0.9 subset match) answer for "Spidey And His Amazing Friends", so its
    /// S05E03 read as Spidey's and the RSS monitor skipped the real one. Year and seasons only
    /// separate rows that name the show equally well.
    /// </summary>
    public static IEnumerable<TvShow> RankForEpisode(IEnumerable<TvShow> shows, string name) =>
        shows
            .Select(s => (Show: s, Score: FileNameParser.FuzzyMatch(s.Name, name)))
            .Where(x => x.Score >= 0.5)
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => FileNameParser.WordOverlap(x.Show.Name, name))
            .ThenByDescending(x => x.Show.Year.HasValue ? 1 : 0)
            .ThenByDescending(x => x.Show.LatestSeason)
            .Select(x => x.Show);

    public static IEnumerable<TvShow> RankForFiling(IEnumerable<TvShow> shows, string name, Func<TvShow, bool> folderExists) =>
        shows
            .Select(s => (Show: s, Score: FileNameParser.FuzzyMatch(s.Name, name)))
            .Where(x => x.Score >= 0.5)
            .OrderByDescending(x => folderExists(x.Show))
            .ThenByDescending(x => x.Score)
            .ThenByDescending(x => FileNameParser.WordOverlap(x.Show.Name, name))
            .Select(x => x.Show);

    /// <summary>Token overlap at or above this reads as the same episode content.</summary>
    private const double TitleDuplicateThreshold = 0.85;

    /// <summary>
    /// Is this release the same content as a file already on disk, posted under shifted episode
    /// numbers? The Woodland Walrus / DJ in a Jam pair arrived as S13E11E12 and was posted again
    /// as S13E12E13, which a number check reads as new content and downloads over.
    ///
    /// Two things must both hold, and the span overlap is the one doing the safety work:
    ///
    /// 1. The release's span must overlap an episode already held. Episodes with no number in
    ///    common are never compared, which is what keeps multi-part titles apart — "The Final
    ///    Page Pt 1" and "Pt 2" are E11 and E12, so they never meet here. Across this library
    ///    the overlap requirement alone removes every false positive the titles produce.
    /// 2. Their distinctive title words must agree. Distinctive is measured against the rest of
    ///    the show rather than a fixed word list: a word in more than a third of the show's
    ///    filenames is that show's filler, which catches "pups"/"save" in PAW Patrol and
    ///    "web"/"x264"/"torrentgalaxy" in Reacher without naming either. When too little is
    ///    left on either side to judge — a release named with no title at all — this abstains
    ///    and the episode numbers decide alone.
    /// </summary>
    public bool IsRenumberedDuplicate(string showName, int season, int episode, int? episodeEnd, string releaseTitle)
    {
        var match = MatchShowForEpisode(showName, null);
        if (match == null || match.Episodes.Count == 0) return false;

        var last = Math.Max(episodeEnd ?? episode, episode);

        var overlapping = match.Episodes
            .Where(e => e.Season == season && e.Episode >= episode && e.Episode <= last)
            .Select(e => e.FileName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (overlapping.Count == 0) return false;

        var filler = ShowFillerWords(match);

        var releaseTokens = FileNameParser.EpisodeTitleTokens(releaseTitle);
        releaseTokens.ExceptWith(filler);
        if (releaseTokens.Count < 2) return false;

        foreach (var fileName in overlapping)
        {
            var fileTokens = FileNameParser.EpisodeTitleTokens(fileName);
            fileTokens.ExceptWith(filler);
            if (fileTokens.Count < 2) continue;

            var similarity = (double)releaseTokens.Intersect(fileTokens).Count()
                             / releaseTokens.Union(fileTokens).Count();

            if (similarity >= TitleDuplicateThreshold
                || releaseTokens.IsSubsetOf(fileTokens)
                || fileTokens.IsSubsetOf(releaseTokens))
            {
                logger.LogInformation(
                    "🔁 Renumbered duplicate (title similarity {Similarity:F2}): '{Release}' is already on disk as '{File}'",
                    similarity, releaseTitle, fileName);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Words that appear in more than a third of a show's episode filenames. Whatever a show
    /// repeats on most of its files is its own boilerplate — release group, source, codec, or a
    /// title formula — and carries no identity, so it is derived per show rather than listed.
    /// </summary>
    public static HashSet<string> ShowFillerWords(TvShow show)
    {
        var fileNames = show.Episodes
            .Select(e => e.FileName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var frequency = new Dictionary<string, int>();
        foreach (var name in fileNames)
            foreach (var token in FileNameParser.EpisodeTitleTokens(name))
                frequency[token] = frequency.GetValueOrDefault(token) + 1;

        // At least 3, so a show with a handful of files keeps its titles.
        var limit = Math.Max(2, fileNames.Count * 3 / 10);
        return frequency.Where(kv => kv.Value > limit).Select(kv => kv.Key).ToHashSet();
    }

    /// <summary>
    /// Does the library already hold this episode — or, for a paired release, every episode it
    /// covers? A partially-held span still returns false: the release is the only way to get the
    /// episodes that are missing, and taking a duplicate of one is cheaper than never getting them.
    /// </summary>
    public bool HasEpisode(string showName, int season, int episode, int? year = null, int? episodeEnd = null)
    {
        var match = MatchShowForEpisode(showName, year);
        var lastEpisode = Math.Max(episodeEnd ?? episode, episode);
        var hasIt = match != null && Enumerable
            .Range(episode, lastEpisode - episode + 1)
            .All(ep => match.Episodes.Any(e => e.Season == season && e.Episode == ep));
        logger.LogInformation("HasEpisode check: {ShowName} S{Season}E{Episode}-E{EpisodeEnd} (year: {Year}) - Matched folder: '{Match}' (year: {MatchYear}, score: {Score}), HasIt: {HasIt}", 
            showName, season, episode, lastEpisode, year, match?.Name ?? "none", match?.Year,
            match != null ? FileNameParser.FuzzyMatch(match.Name, showName) : 0, hasIt);
        return hasIt;
    }

    /// <summary>
    /// The best-ranked show the year allows: with no year, the first; with one, the first of that year,
    /// else the first with no year. Never a show of another year: "Scrubs 2026" would fall back to
    /// "Scrubs (2001)", whose season 9 makes every revival episode an "old season" the RSS monitor skips.
    /// Same rule as DownloadOrganizerService.MatchShowFolder.
    /// </summary>
    public static TvShow? PickByYear(IEnumerable<TvShow> ranked, int? year)
    {
        var list = ranked.ToList();
        return year is null
            ? list.FirstOrDefault()
            : list.FirstOrDefault(s => s.Year == year) ?? list.FirstOrDefault(s => s.Year is null);
    }

    public TvShow? FindTvShow(string name, int? year = null)
    {
        // A row whose folder is gone is deliberately kept (see TombstoneRemovedEpisodes), so a
        // renamed/merged show can tie on score with its own ghost. The caller writes files to
        // FolderPath — rank the folder that still exists first, or the organizer recreates the ghost.
        var result = PickByYear(RankForFiling(db.TvShows.FindAll(), name, s => Directory.Exists(s.FolderPath)), year);

        logger.LogInformation("FindTvShow: '{Name}' (year: {Year}) -> Matched folder: '{Result}' (year: {ResultYear}, score: {Score})", 
            name, year, result?.Name ?? "none", result?.Year,
            result != null ? FileNameParser.FuzzyMatch(result.Name, name) : 0);
        return result;
    }

    public Movie? FindMovie(string name, int? year = null)
    {
        var movies = db.Movies.FindAll().ToList();
        return movies
            .Select(m => (Movie: m, Score: FileNameParser.FuzzyMatch(m.Name, name)))
            .Where(x => x.Score > 0.6 && (!year.HasValue || x.Movie.Year == year))
            .OrderByDescending(x => x.Score)
            .FirstOrDefault().Movie;
    }

    /// <summary>
    /// Like <see cref="FindMovie"/>, but only returns a match confident enough to <b>cancel a download
    /// on</b>. Use this wherever a hit means "don't fetch it"; use FindMovie when a wrong answer only
    /// misfiles something.
    ///
    /// FindMovie's 0.6 fuzzy threshold is right for filing a finished file and far too loose for this:
    /// a sequel differs from its predecessor by one trailing token and scores <b>0.90</b>
    /// ("The Angry Birds Movie" vs "The Angry Birds Movie 2"), so a name-only match would silently
    /// refuse every sequel of a film already held. The year therefore has to agree — FindMovie already
    /// filters on it when known — or the title has to match outright.
    ///
    /// A yearless request consequently needs an exact title and may re-fetch something already held.
    /// That is the safe direction to fail: a duplicate download costs bandwidth, a false positive
    /// costs a film you never get.
    /// </summary>
    public Movie? FindOwnedMovie(string name, int? year)
    {
        var owned = FindMovie(name, year);
        if (owned == null) return null;

        if (!year.HasValue && !string.Equals(owned.Name, name, StringComparison.OrdinalIgnoreCase))
            return null;

        return owned;
    }

    public int GetLatestSeason(string showName)
    {
        var show = FindTvShow(showName);
        return show?.LatestSeason ?? 0;
    }

    public FileNameParser.YearFormat GetPreferredYearFormat() => _preferredYearFormat;

    public async Task<int?> LookupTvShowYearAsync(string name, CancellationToken ct = default)
    {
        try
        {
            using var http = httpFactory.CreateClient();
            http.Timeout = TimeSpan.FromSeconds(10);

            var url = $"https://api.tvmaze.com/singlesearch/shows?q={Uri.EscapeDataString(name)}";
            logger.LogDebug("API call: {Url}", url);

            var response = await http.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogDebug("API returned {Status} for: {Name}", response.StatusCode, name);
                return null;
            }

            var jsonOptions = new System.Text.Json.JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver()
            };
            var json = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(jsonOptions, ct);
            if (json.TryGetProperty("premiered", out var premiered))
            {
                var dateStr = premiered.GetString();
                if (DateTime.TryParse(dateStr, out var date))
                {
                    logger.LogDebug("Found year {Year} for: {Name}", date.Year, name);
                    return date.Year;
                }
            }
        }
        catch (TaskCanceledException ex)
        {
            logger.LogWarning("API timeout for: {Name} - {Message}", name, ex.Message);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("API request failed for: {Name} - {Message}", name, ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to lookup TV show year for: {Name}", name);
        }
        return null;
    }

    public async Task<int?> LookupMovieYearAsync(string name, CancellationToken ct = default)
    {
        try
        {
            using var http = httpFactory.CreateClient();
            var url = $"https://yts.bz/api/v2/list_movies.json?query_term={Uri.EscapeDataString(name)}&limit=1";
            var response = await http.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode) return null;

            var json = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct);
            if (json.TryGetProperty("data", out var data) &&
                data.TryGetProperty("movies", out var movies) &&
                movies.GetArrayLength() > 0)
            {
                return movies[0].GetProperty("year").GetInt32();
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to lookup movie year for: {Name}", name);
        }
        return null;
    }

    private async Task DetectAndNotifyDuplicateFolders(CancellationToken ct)
    {
        try
        {
            logger.LogInformation("🔍 Checking for duplicate show folders...");

            var shows = db.TvShows.FindAll().ToList();
            var duplicateGroups = shows
                .GroupBy(s => s.Name.ToLowerInvariant())
                .Where(g => g.Count() > 1)
                .ToList();

            if (duplicateGroups.Count == 0)
            {
                logger.LogInformation("✅ No duplicate show folders detected");
                return;
            }

            logger.LogInformation("⚠️ Found {Count} show(s) with duplicate folders", duplicateGroups.Count);

            foreach (var group in duplicateGroups)
            {
                var showList = group.ToList();
                var folderNames = string.Join(", ", showList.Select(s => $"{s.Name}{(s.Year.HasValue ? $" ({s.Year})" : "")}"));
                var showKey = group.Key;

                var alreadyNotified = db.NotifiedDuplicates.Exists(n => n.ShowName == showKey);
                if (alreadyNotified)
                {
                    logger.LogDebug("Duplicate folders already notified for: {Show}", showKey);
                    continue;
                }

                logger.LogWarning("Duplicate folders detected for show: {Show} - Folders: {Folders}", showKey, folderNames);

                var message = $"⚠️ *Duplicate Folders Detected*\n\n" +
                             $"Show: `{group.First().Name}`\n" +
                             $"Folders:\n{string.Join("\n", showList.Select(s => $"  • {Path.GetFileName(s.FolderPath)} ({s.Episodes.Count} episodes)"))}\n\n" +
                             $"Consider consolidating these folders to avoid duplicate downloads.";

                await telegram.SendMessageAsync(message, ct);

                db.NotifiedDuplicates.Insert(new NotifiedDuplicate
                {
                    ShowName = showKey,
                    FolderNames = folderNames,
                    NotifiedDate = DateTime.UtcNow
                });

                logger.LogInformation("Telegram notification sent for duplicate folders: {Show}", showKey);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error detecting duplicate folders");
        }
    }
}
