# Architecture

## Current Baseline

`QuranAudioManager` is a .NET minimal API with endpoints for:

- `GET /api/health`
- R2 inventory jobs and reports.
- QuranicAudio catalog sync and catalog/R2 comparison.
- Missing audio download jobs.
- Local audio validation jobs and issue reports.
- Validated audio upload jobs.
- App-level background job status.

Review reports are still planned for a later phase.

## Intended Components

### API Layer

Minimal API endpoints should stay thin:

- Validate request shape.
- Start or query jobs.
- Return database-backed summaries.
- Avoid doing long-running work inline during the HTTP request.

Application services should use `QuranAudioManagerDbContext` directly for persistence. Do not add a repository abstraction over EF Core.

EF Core migrations are generated for review and applied manually. The application must not update the database schema during startup.

### Job Runner

Long-running work should run as Hangfire background jobs:

- R2 inventory sync.
- QuranicAudio catalog sync.
- Download missing files.
- Validate local files.
- Upload ready files.

Hangfire should own job scheduling, execution, retries, and worker coordination. The app should still persist domain-level job summaries and events in SQL Server so app restarts do not erase user-facing progress, counts, or audit details.

The Hangfire dashboard should be disabled, local-only, or protected until authentication is intentionally added.

### Logging

Application logging should use Serilog for structured logs.

Logging should:

- Include useful job, reciter, surah, and file identifiers.
- Avoid credential values, signed URLs, and secret-bearing configuration.
- Keep operational logs separate from domain job events.
- Support console logging during development.
- Support file logging under the gitignored runtime data root if file logs are enabled later.

Serilog is for operational diagnostics. `JobEvents` are for durable, user-facing workflow history.

### Catalog Scraper

Responsible for QuranicAudio HTML discovery:

- Fetch homepage.
- Extract reciter links.
- Fetch reciter pages.
- Extract direct download URLs.
- Store source metadata.

This service should use low concurrency, retry with backoff, and a clear User-Agent.

HTML parsing uses `HtmlAgilityPack`. Catalog data is persisted directly through `QuranAudioManagerDbContext`.

### R2 Inventory Service

Responsible for Cloudflare R2 read-only inventory:

- List configured prefix.
- Parse known key shapes.
- Store remote object metadata.
- Report unmatched keys.

This should run before download planning so the app only downloads what is actually missing.

### Download Service

Responsible for fetching source audio files:

- Use discovered direct URLs.
- Preserve source extension.
- Write to a gitignored local data root.
- Skip non-empty local files.
- Persist failures.
- Download with bounded concurrency, retry, and temporary files.

### Validation Service

Responsible for classifying local file readiness:

- Confirm existence.
- Confirm extension.
- Confirm non-empty file.
- Confirm MP3-like header.
- Mark valid files as ready for upload when they are missing from R2.
- Report invalid, missing, unreadable, or pending files through the API.

This service must not convert, repair, rename, or delete files.

### Upload Service

Responsible for uploading only approved files:

- Require validation status `ValidMp3`.
- Check R2 object existence before upload.
- Upload with `audio/mpeg`.
- Record final result.
- Avoid deletes and moves.
- Update local remote-status metadata and parsed R2 inventory after upload or skip.

## Proposed Local Folder Layout

```text
QuranAudioManager/
  docs/
  data/                         # gitignored
    audio/
      mishari-rashid-al-afasy/
        001.mp3
        002.mp3
      muhammad-khaleel/
        001.mp3
        015.mp3
```

## Proposed R2 Key Layout

```text
quran/{normalized-reciter}/{surah-number}.mp3
```

Example:

```text
quran/yasser-ad-dussary/001.mp3
```

This matches the old uploader's intended prefix-based layout.

## Respectful Scraping Defaults

Suggested initial defaults:

- Catalog page concurrency: `2`.
- Download concurrency per reciter: `2` to `4`.
- Delay between catalog page requests: `500ms` to `1500ms`.
- Retry count: `3`.
- Timeout: `5 minutes` for large audio downloads.
- User-Agent: identify this as a personal QuranAudioManager sync tool.

## Things to Avoid Initially

- Do not implement audio conversion.
- Do not automatically fix corrupted files.
- Do not delete R2 objects.
- Do not move R2 objects.
- Do not assume every reciter has 114 surahs.
- Do not construct download URLs from guessed slugs when the page exposes direct URLs.
