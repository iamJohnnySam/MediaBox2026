using MediaBox2026.Models;
using Microsoft.Extensions.Options;

namespace MediaBox2026.Services;

public class DownloadOrganizerService(
    MediaDatabase db,
    MediaCatalogService catalog,
    TransmissionClient transmission,
    JellyfinClient jellyfin,
    ITelegramNotifier telegram,
    MediaBoxState state,
    IOptionsMonitor<MediaBoxSettings> settings,
    ILogger<DownloadOrganizerService> logger) : BackgroundService
{
    private int _consecutiveFailures = 0;
    private const int MaxConsecutiveFailures = 5;
    private readonly SemaphoreSlim _organizeLock = new(1, 1);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        logger.LogInformation("📋 Download organizer waiting for Telegram readiness...");

        try
        {
            await state.WaitForTelegramReadyAsync(ct);
        }
        catch (OperationCanceledException)
        {
            logger.LogInformation("Download organizer cancelled during Telegram wait");
            return;
        }

        await Task.Delay(TimeSpan.FromSeconds(45), ct);
        logger.LogInformation("🚀 Download organizer started");
        logger.LogInformation("Check interval: {Minutes} minutes", settings.CurrentValue.DownloadOrganizerMinutes);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(ct);
                _consecutiveFailures = 0; // Reset on success
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                logger.LogInformation("🛑 Download organizer shutting down...");
                break;
            }
            catch (IOException ioex)
            {
                _consecutiveFailures++;
                logger.LogError(ioex, "❌ File system error (consecutive failures: {Count}/{Max})", _consecutiveFailures, MaxConsecutiveFailures);
            }
            catch (UnauthorizedAccessException uaex)
            {
                _consecutiveFailures++;
                logger.LogError(uaex, "❌ Access denied error (consecutive failures: {Count}/{Max})", _consecutiveFailures, MaxConsecutiveFailures);
            }
            catch (Exception ex)
            {
                _consecutiveFailures++;
                logger.LogError(ex, "❌ Download organizer error (consecutive failures: {Count}/{Max})", _consecutiveFailures, MaxConsecutiveFailures);
            }

            if (_consecutiveFailures >= MaxConsecutiveFailures)
            {
                logger.LogCritical("🚨 Download organizer reached max consecutive failures. Increasing retry delay.");
                await Task.Delay(TimeSpan.FromMinutes(settings.CurrentValue.DownloadOrganizerMinutes * 2), ct);
                _consecutiveFailures = 0;
                continue;
            }

            try
            {
                await Task.Delay(TimeSpan.FromMinutes(settings.CurrentValue.DownloadOrganizerMinutes), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                logger.LogInformation("🛑 Download organizer shutting down during delay...");
                break;
            }
        }
    }

    /// <summary>
    /// Runs one download organizer cycle. This is the per-cycle work that ExecuteAsync's loop
    /// runs on a timer; it's also callable directly (e.g. via gRPC trigger).
    /// </summary>
    public async Task RunOnceAsync(CancellationToken ct)
    {
        logger.LogInformation("=== Download Organizer Cycle Starting ===");
        if (_consecutiveFailures > 0)
        {
            logger.LogWarning("⚠️ Consecutive failures: {Count}/{Max}", _consecutiveFailures, MaxConsecutiveFailures);
        }

        var checkStart = DateTime.UtcNow;
        await OrganizeAsync(ct);

        var duration = DateTime.UtcNow - checkStart;
        logger.LogInformation("✅ Download organizer cycle completed in {Duration:F1}s", duration.TotalSeconds);
    }

    private async Task OrganizeAsync(CancellationToken ct)
    {
        // Prevent concurrent organization
        if (!await _organizeLock.WaitAsync(0, ct))
        {
            logger.LogDebug("Organize operation already in progress, skipping this cycle");
            return;
        }

        try
        {
            var config = settings.CurrentValue;

            // Validate paths exist
            if (!Directory.Exists(config.DownloadsPath))
            {
                logger.LogWarning("⚠️ Downloads path does not exist: {Path}", config.DownloadsPath);
                return;
            }

            if (!Directory.Exists(config.TvShowsPath))
            {
                logger.LogWarning("⚠️ TV Shows path does not exist, creating: {Path}", config.TvShowsPath);
                Directory.CreateDirectory(config.TvShowsPath);
            }

            if (!Directory.Exists(config.MoviesPath))
            {
                logger.LogWarning("⚠️ Movies path does not exist, creating: {Path}", config.MoviesPath);
                Directory.CreateDirectory(config.MoviesPath);
            }

            // Every torrent Transmission still holds waits, finished or not. "Finished" is percentDone = 1,
            // which comes before Transmission has moved the files out of its incomplete-dir: on 18 Dec 2026
            // a season pack was organized with only S01E01 moved in, and E02-E08 arrived a moment later.
            // TransmissionMonitorService removes each finished torrent (keeping its files) once it is
            // done with it, so the next cycle sees the whole folder.
            var activeTorrents = await transmission.GetTorrentsAsync(ct);
            var activeNames = activeTorrents
                .Select(t => t.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            logger.LogDebug("{Count} torrents still in Transmission to skip during organization", activeNames.Count);

            var movedAny = false;
            var entries = Directory.GetFileSystemEntries(config.DownloadsPath);
            logger.LogInformation("📋 Found {Count} items in downloads folder", entries.Length);

            var processedCount = 0;
            var skippedCount = 0;

            foreach (var entry in entries)
            {
                var name = Path.GetFileName(entry);
                if (activeNames.Contains(name))
                {
                    skippedCount++;
                    logger.LogDebug("Waiting for Transmission to release: {Name}", name);
                    continue;
                }

                try
                {
                    if (Directory.Exists(entry))
                        movedAny |= await ProcessDirectoryAsync(entry, config, ct);
                    else
                        movedAny |= await ProcessFileAsync(entry, config, ct);

                    processedCount++;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "❌ Failed to process: {Entry}", name);
                }
            }

            logger.LogInformation("📊 Organization summary: {Processed} processed, {Skipped} skipped", processedCount, skippedCount);

            if (movedAny)
            {
                logger.LogInformation("📺 Triggering Jellyfin library scan...");
                try
                {
                    await jellyfin.TriggerLibraryScanAsync(ct);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "⚠️ Jellyfin library scan failed (non-critical)");
                }
            }
        }
        finally
        {
            _organizeLock.Release();
        }
    }

    private async Task<bool> ProcessDirectoryAsync(string dirPath, MediaBoxSettings config, CancellationToken ct)
    {
        var folderName = Path.GetFileName(dirPath);
        logger.LogInformation("📁 Processing directory: {FolderName}", folderName);

        // Parse the torrent folder name — it usually has the best title/year info
        var folderParsed = FileNameParser.Parse(folderName);
        logger.LogInformation("📂 Folder parse result: CleanName='{CleanName}', Year={Year}, IsTvShow={IsTvShow}, Quality='{Quality}'",
            folderParsed.CleanName, folderParsed.Year, folderParsed.IsTvShow, folderParsed.Quality);

        // Media first, subtitles after. A subtitle is not allowed to create a destination folder
        // (see MoveMovieFileAsync/MoveTvFileAsync), so it has to be moved *after* the video that
        // establishes one — in Directory.GetFiles order it could arrive first and go to Unknown.
        var allFiles = Directory.GetFiles(dirPath, "*.*", SearchOption.AllDirectories)
            .OrderBy(f => FileNameParser.IsSubtitleFile(f) ? 1 : 0)
            .ThenBy(f => f, StringComparer.Ordinal)
            .ToArray();
        var hasMediaFiles = false;

        // Bonus files (Featurettes/, Extras/, ...) wait until the feature or episodes have a library
        // folder and then go with them; on their own they parse as films and all landed in one Movies folder.
        bool InExtras(string f) => Path.GetRelativePath(dirPath, Path.GetDirectoryName(f)!)
            .Split(Path.DirectorySeparatorChar).Any(FileNameParser.IsExtrasFolder);
        var extras = allFiles.Where(InExtras).ToArray();
        (string Dir, bool IsTv)? home = null;

        foreach (var file in allFiles.Except(extras))
        {
            if (FileNameParser.IsMediaFile(file) || FileNameParser.IsSubtitleFile(file))
            {
                hasMediaFiles = true;
                home ??= await MoveMediaFileAsync(file, config, ct, folderParsed);
            }
            else
            {
                MoveToUnknown(file, config);
            }
        }

        foreach (var file in extras)
        {
            if (!FileNameParser.IsMediaFile(file) && !FileNameParser.IsSubtitleFile(file))
                MoveToUnknown(file, config);
            else if (home is { } h)
            {
                hasMediaFiles = true;
                await MoveExtraAsync(file, h.Dir, h.IsTv, config, ct);
            }
            else
            {
                hasMediaFiles = true;
                await MoveMediaFileAsync(file, config, ct, folderParsed);
            }
        }

        try
        {
            // A torrent folder with no files left goes, empty subfolders (Subs/, Other/, Season 1/) and all.
            // It used to need hasMediaFiles too, so a folder stranded by an earlier run (when empty
            // subfolders still counted as content) was never removed. Torrents still in Transmission never get here.
            if (Directory.Exists(dirPath) && !Directory.EnumerateFiles(dirPath, "*", SearchOption.AllDirectories).Any())
                Directory.Delete(dirPath, recursive: true);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not clean up directory: {Dir}", dirPath);
        }

        return hasMediaFiles;
    }

    private async Task<bool> ProcessFileAsync(string filePath, MediaBoxSettings config, CancellationToken ct)
    {
        if (FileNameParser.IsMediaFile(filePath) || FileNameParser.IsSubtitleFile(filePath))
        {
            await MoveMediaFileAsync(filePath, config, ct);
            return true;
        }

        MoveToUnknown(filePath, config);
        return false;
    }

    /// <returns>The library folder the file went to and whether it is a show's, or null if it went to Unknown.</returns>
    private async Task<(string Dir, bool IsTv)?> MoveMediaFileAsync(string filePath, MediaBoxSettings config, CancellationToken ct, ParsedMediaInfo? folderHint = null)
    {
        var fileName = Path.GetFileName(filePath);
        var fileParsed = FileNameParser.Parse(fileName);
        logger.LogInformation("🎞️ File parse result: '{FileName}' → CleanName='{CleanName}', Year={Year}, IsTvShow={IsTvShow}, Quality='{Quality}'",
            fileName, fileParsed.CleanName, fileParsed.Year, fileParsed.IsTvShow, fileParsed.Quality);

        // Merge: prefer the folder hint's title/year when the file parse looks weak
        var parsed = fileParsed;
        if (folderHint != null)
        {
            // An episode inside a season pack: "S01 Complete" made the folder name longer than the
            // file's, so it won the length test below and became a show of its own.
            var hintName = fileParsed.IsTvShow
                ? FileNameParser.StripPackTag(folderHint.CleanName)
                : folderHint.CleanName;

            // Use folder name when the file name doesn't carry a meaningful clean name
            // (e.g., a generic name like "movie.mkv" or the folder name is richer)
            // A subtitle's filename describes a language, not a title — "Bahasa Indonesia.ind.srt",
            // "SDH.eng.HI.srt". Inside a torrent folder the folder is always the better source, and
            // taking the file's own name while borrowing only the folder's *year* is what produced
            // "Bahasa Indonesia (2026)" as a film (issue #5).
            bool fileNameIsWeak = string.IsNullOrWhiteSpace(fileParsed.CleanName)
                || FileNameParser.IsSubtitleFile(fileName)
                || fileParsed.CleanName.Equals(Path.GetFileNameWithoutExtension(fileName), StringComparison.OrdinalIgnoreCase)
                || fileParsed.CleanName.Length < hintName.Length;

            if (fileNameIsWeak)
            {
                logger.LogInformation("📂 Using folder name hint for classification: '{FolderName}'", hintName);
                parsed = new ParsedMediaInfo
                {
                    OriginalFileName = fileParsed.OriginalFileName,
                    CleanName = hintName,
                    Year = fileParsed.Year ?? folderHint.Year,
                    Season = fileParsed.Season ?? folderHint.Season,
                    Episode = fileParsed.Episode ?? folderHint.Episode,
                    Quality = fileParsed.Quality ?? folderHint.Quality,
                };
            }
            else if (!fileParsed.Year.HasValue && folderHint.Year.HasValue)
            {
                logger.LogInformation("📅 Borrowing year {Year} from folder hint for: '{FileName}'", folderHint.Year, fileName);
                parsed = new ParsedMediaInfo
                {
                    OriginalFileName = fileParsed.OriginalFileName,
                    CleanName = fileParsed.CleanName,
                    Year = folderHint.Year,
                    Season = fileParsed.Season,
                    Episode = fileParsed.Episode,
                    Quality = fileParsed.Quality ?? folderHint.Quality,
                };
            }
        }

        logger.LogInformation("✅ Final classification: CleanName='{CleanName}', Year={Year}, IsTvShow={IsTvShow}",
            parsed.CleanName, parsed.Year, parsed.IsTvShow);

        var dir = parsed.IsTvShow
            ? await MoveTvShowFileAsync(filePath, parsed, config, ct)
            : await MoveMovieFileAsync(filePath, parsed, config, ct);
        return dir is null ? null : (dir, parsed.IsTvShow);
    }

    /// <summary>
    /// A subtitle named after its video, keeping its original name as the distinguishing tail:
    /// "The.Office.S01E03.mkv" + "3_English.srt" -> "The.Office.S01E03.3_English.srt".
    ///
    /// Jellyfin associates an external subtitle by the video's filename stem and reads the trailing
    /// tokens as language/flags, so this is what makes it load at all — "3_English.srt" matches
    /// nothing. Keeping the original tail rather than mapping it to a language code costs no lookup
    /// table and keeps two subtitles for one episode distinct, which is what the (1)/(2) collision
    /// suffixes destroyed: they were unrecoverable once several episodes shared a folder (issue #6).
    /// </summary>
    public static string BuildSubtitleName(string videoFileName, string subtitleFileName) =>
        Path.GetFileNameWithoutExtension(videoFileName) + "." +
        Path.GetFileNameWithoutExtension(subtitleFileName) +
        Path.GetExtension(subtitleFileName);

    /// <summary>
    /// The video in <paramref name="dir"/> a subtitle belongs to, or null. For an episode it must be
    /// the same season+episode; for a film the largest media file, which is the feature rather than a
    /// sample or an extra.
    /// </summary>
    private static string? FindVideoFor(string dir, int? season, int? episode)
    {
        if (!Directory.Exists(dir)) return null;

        var videos = Directory.GetFiles(dir)
            .Where(FileNameParser.IsMediaFile)
            .ToList();
        if (videos.Count == 0) return null;

        if (season.HasValue && episode.HasValue)
            return videos.FirstOrDefault(v =>
            {
                var p = FileNameParser.Parse(Path.GetFileName(v));
                return p.Season == season && p.Episode == episode;
            });

        return videos.OrderByDescending(v => new FileInfo(v).Length).First();
    }

    /// <summary>
    /// The library folder already holding this show, or null. FindTvShow answers from the DB, which
    /// lags the disk by up to MediaScanHours, and the year lookup can time out; either way a show
    /// whose folder exists got a second one. A year only separates folders when the release names it.
    /// </summary>
    public static string? MatchShowFolder(IEnumerable<string> folderNames, string name, int? year) =>
        folderNames.FirstOrDefault(f =>
        {
            var (folderTitle, folderYear) = FileNameParser.ParseFolderName(f);
            return FileNameParser.FuzzyMatch(folderTitle, name) == 1.0
                && (year is null || folderYear is null || year == folderYear);
        });

    private async Task<string?> MoveTvShowFileAsync(string filePath, ParsedMediaInfo parsed, MediaBoxSettings config, CancellationToken ct)
    {
        var show = catalog.FindTvShow(parsed.CleanName, parsed.Year);
        string baseDir;

        if (show != null)
        {
            baseDir = show.FolderPath;
        }
        else if (MatchShowFolder(
            Directory.GetDirectories(config.TvShowsPath).Select(d => Path.GetFileName(d)),
            parsed.CleanName, parsed.Year) is { } onDisk)
        {
            baseDir = Path.Combine(config.TvShowsPath, onDisk);
            logger.LogInformation("Using existing folder not yet in the catalog: {Folder}", onDisk);
        }
        else
        {
            var year = parsed.Year;
            if (!year.HasValue)
            {
                logger.LogInformation("Looking up year for: {ShowName}", parsed.CleanName);
                year = await catalog.LookupTvShowYearAsync(parsed.CleanName, ct);

                if (year.HasValue)
                {
                    logger.LogInformation("Found year {Year} for: {ShowName}", year.Value, parsed.CleanName);
                }
                else
                {
                    logger.LogWarning("⚠️ Could not determine year for: {ShowName} - creating folder without year", parsed.CleanName);
                }
            }

            var folderName = FileNameParser.BuildFolderName(parsed.CleanName, year, catalog.GetPreferredYearFormat());

            var existingFolder = Directory.GetDirectories(config.TvShowsPath)
                .FirstOrDefault(d => string.Equals(Path.GetFileName(d), folderName, StringComparison.OrdinalIgnoreCase));

            if (existingFolder != null)
            {
                baseDir = existingFolder;
                logger.LogDebug("Using existing folder (case-insensitive match): {Folder}", Path.GetFileName(existingFolder));
            }
            else if (FileNameParser.IsSubtitleFile(filePath))
            {
                logger.LogInformation("📝 Subtitle with no matching show, sending to Unknown: {File}", Path.GetFileName(filePath));
                MoveToUnknown(filePath, config);
                return null;
            }
            else
            {
                baseDir = Path.Combine(config.TvShowsPath, folderName);
                Directory.CreateDirectory(baseDir);
                logger.LogInformation("Created new folder: {Folder}", folderName);
            }
        }

        var seasonDir = Path.Combine(baseDir, $"Season {parsed.Season!.Value:D2}");
        Directory.CreateDirectory(seasonDir);

        var destName = Path.GetFileName(filePath);
        if (!FileNameParser.IsSubtitleFile(filePath))
            destName = FileNameParser.WithSeasonTag(destName, parsed.Season.Value);
        else
        {
            var video = FindVideoFor(seasonDir, parsed.Season, parsed.Episode);
            if (video == null)
            {
                logger.LogInformation("📝 No S{Season:D2}E{Episode:D2} video to attach subtitle to, sending to Unknown: {File}",
                    parsed.Season!.Value, parsed.Episode ?? 0, destName);
                MoveToUnknown(filePath, config);
                return null;
            }
            destName = BuildSubtitleName(Path.GetFileName(video), destName);
        }

        var destPath = Path.Combine(seasonDir, destName);
        if (File.Exists(destPath))
            destPath = GetUniquePath(destPath);

        File.Move(filePath, destPath);
        var msg = $"📺 Organized: {Path.GetFileName(filePath)} → {Path.GetFileName(baseDir)}/Season {parsed.Season.Value:D2}/";
        logger.LogInformation(msg);
        state.AddActivity(msg);
        await telegram.SendSubscribersMessageAsync(msg, ct);
        return baseDir;
    }

    private async Task<string?> MoveMovieFileAsync(string filePath, ParsedMediaInfo parsed, MediaBoxSettings config, CancellationToken ct)
    {
        var movie = catalog.FindMovie(parsed.CleanName, parsed.Year);
        string destDir;

        if (movie != null)
        {
            destDir = movie.FolderPath;
        }
        else
        {
            var year = parsed.Year;
            if (!year.HasValue)
            {
                logger.LogInformation("Looking up year for: {MovieName}", parsed.CleanName);
                year = await catalog.LookupMovieYearAsync(parsed.CleanName, ct);

                if (year.HasValue)
                {
                    logger.LogInformation("Found year {Year} for: {MovieName}", year.Value, parsed.CleanName);
                }
                else
                {
                    logger.LogWarning("⚠️ Could not determine year for: {MovieName} - creating folder without year", parsed.CleanName);
                }
            }

            var folderName = FileNameParser.BuildFolderName(parsed.CleanName, year, catalog.GetPreferredYearFormat());

            var existingFolder = Directory.GetDirectories(config.MoviesPath)
                .FirstOrDefault(d => string.Equals(Path.GetFileName(d), folderName, StringComparison.OrdinalIgnoreCase));

            if (existingFolder != null)
            {
                destDir = existingFolder;
                logger.LogDebug("Using existing folder (case-insensitive match): {Folder}", Path.GetFileName(existingFolder));
            }
            else if (FileNameParser.IsSubtitleFile(filePath))
            {
                // A subtitle carrying no video must never mint a movie folder from its own filename.
                // "SDH.eng.HI.srt" parses as the film "Sdh Eng Hi", which is how 19 folders named
                // after subtitle languages appeared under Movies (issue #5).
                logger.LogInformation("📝 Subtitle with no matching video, sending to Unknown: {File}", Path.GetFileName(filePath));
                MoveToUnknown(filePath, config);
                return null;
            }
            else
            {
                destDir = Path.Combine(config.MoviesPath, folderName);
                Directory.CreateDirectory(destDir);
                logger.LogInformation("Created new folder: {Folder}", folderName);
            }
        }

        var destName = Path.GetFileName(filePath);
        if (FileNameParser.IsSubtitleFile(filePath))
        {
            var video = FindVideoFor(destDir, null, null);
            if (video == null)
            {
                logger.LogInformation("📝 No video in {Folder} to attach subtitle to, sending to Unknown: {File}",
                    Path.GetFileName(destDir), destName);
                MoveToUnknown(filePath, config);
                return null;
            }
            destName = BuildSubtitleName(Path.GetFileName(video), destName);
        }

        var destPath = Path.Combine(destDir, destName);
        if (File.Exists(destPath))
            destPath = GetUniquePath(destPath);

        File.Move(filePath, destPath);
        var msg = $"🎬 Organized: {Path.GetFileName(filePath)} → {Path.GetFileName(destDir)}/";
        logger.LogInformation(msg);
        state.AddActivity(msg);
        await telegram.SendSubscribersMessageAsync(msg, ct);
        return destDir;
    }

    /// <summary>
    /// A bonus file filed with the item it came with. A show's goes to Season 00 as the next S00Exx:
    /// Jellyfin and AtomTVOS both list specials, while AtomTVOS skips an extras folder. A film's goes to
    /// its extras folder (Jellyfin's convention); beside the feature AtomTVOS could take it for the film.
    /// </summary>
    private async Task MoveExtraAsync(string filePath, string home, bool isTv, MediaBoxSettings config, CancellationToken ct)
    {
        var name = Path.GetFileName(filePath);
        string dir;
        if (isTv)
        {
            // ponytail: a show's bonus subtitle can't be paired to its renamed S00Exx video, so it goes to Unknown
            if (FileNameParser.IsSubtitleFile(filePath)) { MoveToUnknown(filePath, config); return; }
            dir = Path.Combine(home, "Season 00");
            Directory.CreateDirectory(dir);
            var next = Directory.GetFiles(dir).Where(FileNameParser.IsMediaFile)
                .Select(f => FileNameParser.Parse(Path.GetFileName(f)))
                .Where(p => p.Season == 0).Select(p => p.Episode ?? 0)
                .DefaultIfEmpty(0).Max() + 1;
            name = $"S00E{next:D2} - {name}";
        }
        else
        {
            dir = Path.Combine(home, "extras");
            Directory.CreateDirectory(dir);
        }

        var destPath = Path.Combine(dir, name);
        if (File.Exists(destPath))
            destPath = GetUniquePath(destPath);
        File.Move(filePath, destPath);
        var msg = $"🎁 Organized extra: {Path.GetFileName(filePath)} → {Path.GetFileName(home)}/{Path.GetFileName(dir)}/";
        logger.LogInformation(msg);
        state.AddActivity(msg);
        await telegram.SendSubscribersMessageAsync(msg, ct);
    }

    private void MoveToUnknown(string filePath, MediaBoxSettings config)
    {
        try
        {
            Directory.CreateDirectory(config.UnknownPath);
            var destPath = Path.Combine(config.UnknownPath, Path.GetFileName(filePath));
            if (File.Exists(destPath))
                destPath = GetUniquePath(destPath);
            File.Move(filePath, destPath);
            logger.LogDebug("Moved to unknown: {File}", Path.GetFileName(filePath));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to move file to unknown: {File}", filePath);
        }
    }

    private static string GetUniquePath(string path)
    {
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        var counter = 1;
        string newPath;
        do
        {
            newPath = Path.Combine(dir, $"{name} ({counter}){ext}");
            counter++;
        } while (File.Exists(newPath));
        return newPath;
    }
}
