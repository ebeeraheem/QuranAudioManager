# Architecture

## Current Baseline

`QuranAudioManager` starts as a .NET minimal API with one endpoint:

- `GET /api/health`

The app has no scraping, downloading, validation, or upload implementation yet.

## Intended Components

### API Layer

Minimal API endpoints should stay thin:

- Validate request shape.
- Start or query jobs.
- Return database-backed summaries.
- Avoid doing long-running work inline during the HTTP request.

### Job Runner

Long-running work should run as background jobs:

- R2 inventory sync.
- QuranicAudio catalog sync.
- Download missing files.
- Validate local files.
- Upload ready files.

Jobs should persist status and events in SQLite so app restarts do not erase progress.

### Catalog Scraper

Responsible for QuranicAudio HTML discovery:

- Fetch homepage.
- Extract reciter links.
- Fetch reciter pages.
- Extract direct download URLs.
- Store source metadata.

This service should use low concurrency, retry with backoff, and a clear User-Agent.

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

### Validation Service

Responsible for classifying local file readiness:

- Confirm existence.
- Confirm extension.
- Confirm non-empty file.
- Confirm MP3-like header.

This service must not convert, repair, rename, or delete files.

### Upload Service

Responsible for uploading only approved files:

- Require validation status `ValidMp3`.
- Check R2 object existence before upload.
- Upload with `audio/mpeg`.
- Record final result.

## Proposed Local Folder Layout

```text
QuranAudioManager/
  docs/
  data/                         # gitignored
    quran-audio-manager.db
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
