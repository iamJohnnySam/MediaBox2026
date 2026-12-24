# Graph Report - .  (2026-12-24)

## Corpus Check
- 53 files · ~59,616 words
- Verdict: corpus is large enough that graph structure adds value.

## Summary
- 655 nodes · 1331 edges · 33 communities (29 shown, 4 thin omitted)
- Extraction: 98% EXTRACTED · 2% INFERRED · 0% AMBIGUOUS · INFERRED: 27 edges (avg confidence: 0.86)
- Token cost: 126,429 input · 0 output

## Community Hubs (Navigation)
- [[_COMMUNITY_gRPC Control Service|gRPC Control Service]]
- [[_COMMUNITY_Audit & Improvement Docs|Audit & Improvement Docs]]
- [[_COMMUNITY_Telegram Bot Service|Telegram Bot Service]]
- [[_COMMUNITY_File Name Parser|File Name Parser]]
- [[_COMMUNITY_Media Catalog Scanner|Media Catalog Scanner]]
- [[_COMMUNITY_Crash Reporter & Logging|Crash Reporter & Logging]]
- [[_COMMUNITY_Transmission & Jellyfin Clients|Transmission & Jellyfin Clients]]
- [[_COMMUNITY_Episode Guide|Episode Guide]]
- [[_COMMUNITY_Media Models & Dev Guide|Media Models & Dev Guide]]
- [[_COMMUNITY_LiteDB Media Database|LiteDB Media Database]]
- [[_COMMUNITY_Tower Telegram Notifier|Tower Telegram Notifier]]
- [[_COMMUNITY_Download Organizer|Download Organizer]]
- [[_COMMUNITY_Transmission Monitor|Transmission Monitor]]
- [[_COMMUNITY_Telegram Auth Store|Telegram Auth Store]]
- [[_COMMUNITY_Movie Watchlist|Movie Watchlist]]
- [[_COMMUNITY_Launch Settings|Launch Settings]]
- [[_COMMUNITY_Duplicate Episode Pruner|Duplicate Episode Pruner]]
- [[_COMMUNITY_RSS Feed Monitor|RSS Feed Monitor]]
- [[_COMMUNITY_Project & Packages|Project & Packages]]
- [[_COMMUNITY_Tower Update Consumer|Tower Update Consumer]]
- [[_COMMUNITY_Telegram Safe Send Helpers|Telegram Safe Send Helpers]]
- [[_COMMUNITY_Settings File IO|Settings File IO]]
- [[_COMMUNITY_Telegram Dispatcher Interface|Telegram Dispatcher Interface]]
- [[_COMMUNITY_RSS & Quality Docs|RSS & Quality Docs]]
- [[_COMMUNITY_Logging Docs|Logging Docs]]
- [[_COMMUNITY_Deploy Script|Deploy Script]]
- [[_COMMUNITY_Download Organizer Doc|Download Organizer Doc]]
- [[_COMMUNITY_Media Scanner Doc|Media Scanner Doc]]
- [[_COMMUNITY_Watchlist Doc|Watchlist Doc]]

## God Nodes (most connected - your core abstractions)
1. `TelegramBotService` - 39 edges
2. `FileNameParser` - 38 edges
3. `MediaBoxControlService` - 35 edges
4. `MediaCatalogService` - 31 edges
5. `Task` - 29 edges
6. `ServerCallContext` - 27 edges
7. `CancellationToken` - 27 edges
8. `Task` - 27 edges
9. `MediaBox2026 README` - 24 edges
10. `MediaBox2026 Project Audit` - 23 edges

## Surprising Connections (you probably didn't know these)
- `Rolling Log Files (Logs/YYYY/MM/mediabox-*.log)` --semantically_similar_to--> `InMemoryLoggerProvider`  [INFERRED] [semantically similar]
  QUICK_START_GUIDE.md → MediaBox2026/Services/InMemoryLogProvider.cs
- `NewsRssFeedService (RSS/Atom news to Telegram)` --semantically_similar_to--> `RssFeedMonitorService`  [INFERRED] [semantically similar]
  IMPLEMENTATION_SUMMARY.md → MediaBox2026/Services/RssFeedMonitorService.cs
- `Telegram Single-Chat Password Authentication` --conceptually_related_to--> `TelegramAuthStore`  [INFERRED]
  README.md → MediaBox2026/Services/TelegramAuthStore.cs
- `/subscribe and /feeds Telegram Commands` --conceptually_related_to--> `TelegramBotService`  [INFERRED]
  RSS_NEWS_TROUBLESHOOTING.md → MediaBox2026/Services/TelegramBotService.cs
- `Automated Telegram Notifications` --conceptually_related_to--> `DownloadOrganizerService`  [INFERRED]
  README.md → MediaBox2026/Services/DownloadOrganizerService.cs

## Import Cycles
- None detected.

## Hyperedges (group relationships)
- **Self-Healing Service Pattern** — transmission_monitor_service, youtube_download_service, media_scanner_service, download_organizer_service, movie_watchlist_service, news_rss_feed_service [INFERRED 0.85]
- **Episode guide reads/writes DispatchedEpisodes tombstones shared with RSS monitor** — claude_episode_guide, claude_episode_tombstones, models_mediamodels_dispatchedepisode, services_rssfeedmonitorservice_rssfeedmonitorservice, services_filenameparser_filenameparser_fuzzymatch, claude_season_wide_controls [INFERRED 0.85]
- **Phase 1 background services sharing the failure-tracking loop template** — services_transmissionmonitorservice_transmissionmonitorservice, services_downloadorganizerservice_downloadorganizerservice, services_moviewatchlistservice_moviewatchlistservice, services_mediascannerservice_mediascannerservice, project_completion_summary_youtubedownloadservice, implementation_summary_newsrssfeedservice, project_audit_and_improvements_background_service_template [EXTRACTED 1.00]
- **News RSS subscription, dedup and diagnostics pipeline** — implementation_summary_newsrssfeedservice, implementation_summary_rss_feed_subscription, implementation_summary_processed_feed_item, implementation_summary_checkfeeds_command, rss_news_troubleshooting_subscribe_commands [EXTRACTED 1.00]

## Communities (33 total, 4 thin omitted)

### Community 0 - "gRPC Control Service"
Cohesion: 0.08
Nodes (32): AddEpisodeTorrentArg, DownloadList, Empty, EpisodeGuide, EpisodeIgnoreArg, EpisodeTorrentQuery, LibraryQuery, CancellationToken (+24 more)

### Community 1 - "Audit & Improvement Docs"
Cohesion: 0.06
Nodes (40): SQLite WAL + PRAGMA integrity_check at Startup, Emoji-indexed Logging Convention, /health Endpoint, Startup Configuration Validation, Code Improvements Summary, Telegram API Retry with Backoff (429-aware), /checkfeeds and /checknews Telegram Commands, DiagnosticNewsFeed Utility (+32 more)

### Community 2 - "Telegram Bot Service"
Cohesion: 0.12
Nodes (18): HttpClient, long, CancellationToken, ConcurrentDictionary, InlineButton, int, JsonElement, JsonSerializerOptions (+10 more)

### Community 3 - "File Name Parser"
Cohesion: 0.11
Nodes (12): <=720p Quality Acceptance Rule, Tombstone ShowName Fuzzy Matching (>=0.5), GeneratedRegex, HashSet, int, ParsedMediaInfo, string, YearFormat (+4 more)

### Community 4 - "Media Catalog Scanner"
Cohesion: 0.09
Nodes (18): double, FileName, Gone, Key, CancellationToken, Dictionary, Episode, HashSet (+10 more)

### Community 5 - "Crash Reporter & Logging"
Cohesion: 0.06
Nodes (25): ConcurrentQueue, EventId, ILoggerProvider, InMemoryLogSink, IReadOnlyList, LogLevel, bool, Exception (+17 more)

### Community 6 - "Transmission & Jellyfin Clients"
Cohesion: 0.10
Nodes (24): JsonObject, MIT License (unfilled template placeholders), CancellationToken, DateTime, int, Task, TimeSpan, bool (+16 more)

### Community 7 - "Episode Guide"
Cohesion: 0.12
Nodes (21): Choices, EztvTorrent, Items, CancellationToken, ConcurrentDictionary, Episode, Error, HashSet (+13 more)

### Community 8 - "Media Models & Dev Guide"
Cohesion: 0.09
Nodes (32): deploy.sh Publish-Copy-Restart Workflow, Episode Guide (Aired vs On Disk), DispatchedEpisodes Tombstones, EZTV Torrent API, EZTV Domain Drift (fix via EztvApiUrl), Graphify Knowledge Graph (graphify-out), MediaBox2026 CLAUDE.md Dev Guide, mediabox.service systemd Unit (+24 more)

### Community 9 - "LiteDB Media Database"
Cohesion: 0.12
Nodes (17): Entity, Expression, Id, K, Func, IEnumerable, ILogger, JsonSerializerOptions (+9 more)

### Community 10 - "Tower Telegram Notifier"
Cohesion: 0.19
Nodes (15): ButtonRow, GrpcChannel, ITelegramNotifier, CancellationToken, IEnumerable, ILogger, InlineButton, IOptionsMonitor (+7 more)

### Community 11 - "Download Organizer"
Cohesion: 0.24
Nodes (10): Dir, IsTv, CancellationToken, IEnumerable, int, ParsedMediaInfo, SemaphoreSlim, Task (+2 more)

### Community 12 - "Transmission Monitor"
Cohesion: 0.17
Nodes (12): CancellationToken, DateTime, HashSet, IEnumerable, int, List, Movie, Task (+4 more)

### Community 13 - "Telegram Auth Store"
Cohesion: 0.11
Nodes (7): ILogger, IOptionsMonitor, List, object, MediaDatabase, TelegramAuthStore, TelegramSubscriber

### Community 14 - "Movie Watchlist"
Cohesion: 0.20
Nodes (12): CancellationToken, DateTime, int, Task, TaskCompletionSource, WatchlistItem, YTS Rate Limit (1 call/second), Interactive /movie Search Session (+4 more)

### Community 15 - "Launch Settings"
Cohesion: 0.13
Nodes (15): ASPNETCORE_ENVIRONMENT, applicationUrl, commandName, dotnetRunMessages, environmentVariables, launchBrowser, applicationUrl, commandName (+7 more)

### Community 16 - "Duplicate Episode Pruner"
Cohesion: 0.20
Nodes (15): describe(), main(), md5(), parse(), probe(), quality_key(), Real stream facts, or None if ffprobe cannot read the file., Higher is better. Picture height first -- more resolution is the thing being ask (+7 more)

### Community 17 - "RSS Feed Monitor"
Cohesion: 0.41
Nodes (4): CancellationToken, Task, PendingDownload, RssFeedMonitorService

### Community 18 - "Project & Packages"
Cohesion: 0.17
Nodes (10): net10.0, Google.Protobuf (3.35.1), Grpc.AspNetCore (2.80.0), Grpc.Net.Client (2.80.0), Grpc.Tools (2.81.1), Microsoft.Data.Sqlite (10.0.10), Serilog.AspNetCore (10.0.0), Serilog.Sinks.File (7.0.0) (+2 more)

### Community 19 - "Tower Update Consumer"
Cohesion: 0.31
Nodes (7): BackgroundService, CancellationToken, Task, TimeSpan, TowerTelegramClient, TowerUpdateConsumer, Update

### Community 20 - "Telegram Safe Send Helpers"
Cohesion: 0.25
Nodes (8): TrySendMessageAsync / TrySendInlineKeyboardAsync Safe Wrappers, CancellationToken, ILogger, InlineButton, ITelegramNotifier, List, Task, TelegramExtensions

### Community 21 - "Settings File IO"
Cohesion: 0.31
Nodes (5): Dictionary, HashSet, JsonElement, MediaBoxSettingsIo, Utf8JsonWriter

### Community 22 - "Telegram Dispatcher Interface"
Cohesion: 0.47
Nodes (3): CancellationToken, Task, ITelegramDispatcher

### Community 23 - "RSS & Quality Docs"
Cohesion: 0.50
Nodes (4): News RSS Feed Service, Reset Quality Notifications, RSS Feed Monitor Service, RSS News Feed Feature

### Community 24 - "Logging Docs"
Cohesion: 0.67
Nodes (3): Instance-Based Logging, Log File Naming Scheme, Logging Configuration

## Ambiguous Edges - Review These
- `.WaitForTelegramReadyAsync()` → `NewsRssFeedService (RSS/Atom news to Telegram)`  [AMBIGUOUS]
  IMPLEMENTATION_SUMMARY.md · relation: calls
- `MediaBox2026 README` → `MIT License (unfilled template placeholders)`  [AMBIGUOUS]
  LICENSE.txt · relation: conceptually_related_to

## Knowledge Gaps
- **160 isolated node(s):** `net10.0`, `Google.Protobuf (3.35.1)`, `Grpc.AspNetCore (2.80.0)`, `Grpc.Net.Client (2.80.0)`, `Grpc.Tools (2.81.1)` (+155 more)
  These have ≤1 connection - possible missing edges or undocumented components.
- **4 thin communities (<3 nodes) omitted from report** — run `graphify query` to explore isolated nodes.

## Suggested Questions
_Questions this graph is uniquely positioned to answer:_

- **What is the exact relationship between `.WaitForTelegramReadyAsync()` and `NewsRssFeedService (RSS/Atom news to Telegram)`?**
  _Edge tagged AMBIGUOUS (relation: calls) - confidence is low._
- **What is the exact relationship between `MediaBox2026 README` and `MIT License (unfilled template placeholders)`?**
  _Edge tagged AMBIGUOUS (relation: conceptually_related_to) - confidence is low._
- **Why does `MediaBox2026 README` connect `Transmission & Jellyfin Clients` to `Audit & Improvement Docs`, `Telegram Bot Service`, `File Name Parser`, `Media Catalog Scanner`, `Crash Reporter & Logging`, `LiteDB Media Database`, `Download Organizer`, `Transmission Monitor`, `Movie Watchlist`, `RSS Feed Monitor`?**
  _High betweenness centrality (0.280) - this node is a cross-community bridge._
- **Why does `MediaBox2026 Project Audit` connect `Audit & Improvement Docs` to `Telegram Bot Service`, `Media Catalog Scanner`, `Transmission & Jellyfin Clients`, `Media Models & Dev Guide`, `LiteDB Media Database`, `Download Organizer`, `Transmission Monitor`, `Movie Watchlist`, `RSS Feed Monitor`?**
  _High betweenness centrality (0.153) - this node is a cross-community bridge._
- **Why does `MediaCatalogService` connect `Media Catalog Scanner` to `Media Models & Dev Guide`, `Audit & Improvement Docs`, `Transmission & Jellyfin Clients`?**
  _High betweenness centrality (0.147) - this node is a cross-community bridge._
- **Are the 2 inferred relationships involving `TelegramBotService` (e.g. with `Telegram Bot Commands (/status, /downloads, /watchlist, /movie, /add, /remove, /scan)` and `/subscribe and /feeds Telegram Commands`) actually correct?**
  _`TelegramBotService` has 2 INFERRED edges - model-reasoned connections that need verification._
- **What connects `net10.0`, `Google.Protobuf (3.35.1)`, `Grpc.AspNetCore (2.80.0)` to the rest of the system?**
  _171 weakly-connected nodes found - possible documentation gaps or missing edges._