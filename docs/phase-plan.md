# Phase Plan

## Phase 0 - Project Baseline

Status: initialized.

Scope:

- Create a new .NET minimal API project named `QuranAudioManager`.
- Remove template weather behavior.
- Add a simple `/api/health` endpoint.
- Add `.gitignore` entries for large local data folders and local database artifact files.
- Add planning docs for review.

Exit criteria:

- Project builds from a clean restore.
- No scraper, downloader, validator, or uploader behavior exists yet.

## Phase 1 - Configuration and Local Storage

Status: implemented.

Purpose:

Define the durable local shape before any network-heavy work begins.

Implemented work:

- Added strongly typed options for:
  - QuranicAudio base URL.
  - Local data root.
  - SQL Server connection string.
  - R2 bucket name, account ID, credentials, region, service URL, and key prefix.
  - Respectful scraping limits: request delay, max concurrency, retry count, and timeout.
- Added safe committed defaults in `appsettings.json`.
- Added a `UserSecretsId` so R2 credentials can live in user-secrets.
- Kept all local payloads under the gitignored default runtime root, `data/`.
- Added startup validation for non-secret configuration.
- Added local storage path resolution from the app content root.
- Startup creates missing runtime directories for:
  - `data/`
  - `data/audio/`
- Stored audio files separately from the SQL Server database:
  - `data/audio/{normalized-reciter}/{surah-number}.{extension}`
- Expanded `GET /api/health` with non-secret runtime configuration and storage path information.

Resolved decisions:

- The local runtime root defaults to repo-local `data/`.
- R2 credentials use new `QuranAudioManager` configuration names under the `R2` section.
- Phase 1 defines database configuration only; provider selection remains a Phase 2 decision.
- Serilog will be used for structured application logging.
- Hangfire will be used for background job scheduling and execution.

Exit criteria:

- The app starts with safe defaults and without R2 credentials.
- Runtime directories are created at startup, but the SQL Server database and schema are not created or migrated automatically.
- Health output confirms resolved runtime paths and whether R2 credentials are configured without exposing secrets.

## Phase 2 - SQL Server Schema, Logging, and Job Infrastructure

Status: implemented.

Purpose:

Make the app restart-safe and observable before network-heavy jobs are introduced.

Implemented tables:

- `Reciters`: site ID, display name, normalised name, source page URL, collection type, first seen timestamp.
- `RecitationFiles`: reciter ID, surah number, surah name, duration text, source download URL, source extension, local path, validation status, remote status.
- `RemoteObjects`: bucket, key, reciter name, surah number, size, ETag, last modified timestamp.
- `Jobs`: app job ID, Hangfire job ID, job type, status, counters, created/started/completed timestamps.
- `JobEvents`: job ID, timestamp, severity, message.

Implemented approach:

- Added EF Core with SQL Server and an initial migration.
- Added Serilog as the structured logging provider.
- Added Hangfire as the background job runner.
- Configured Hangfire to use the same SQL Server database as app data.
- Kept Hangfire execution state separate from app-level `Jobs` and `JobEvents`.
- Kept Hangfire Dashboard disabled by default.
- Added Swagger UI in development.
- Moved EF Core source files under `Persistence/` so they do not collide with the runtime `data/` folder on case-insensitive file systems.

Resolved decisions:

- Use EF Core migrations for schema clarity.
- Use the configured app SQL Server database for Hangfire storage.
- Do not use the repository pattern. EF Core already provides repository and unit-of-work behavior through `DbContext` and `DbSet`.
- Application services should inject and use `QuranAudioManagerDbContext` directly.
- Do not apply migrations or otherwise update the database at application startup. Generate migrations for review, then apply database updates manually.

Exit criteria:

- The project builds with Serilog, Hangfire, EF Core SQL Server, and the initial schema migration.
- The app does not apply database migrations at startup.
- Hangfire is configured against the same SQL Server connection string as app data.
- Swagger UI is available in development.

## Phase 3 - R2 Inventory

Status: implemented.

Purpose:

Know what already exists in the bucket before scraping or downloading anything.

Implemented behavior:

- List objects under the configured key prefix, currently expected to be `quran/`.
- Parse keys shaped like `quran/{normalized-reciter}/{001..114}.mp3`.
- Store parsed object inventory in SQL Server.
- Mark unexpected keys separately instead of deleting or moving them.
- Enqueue the inventory operation through Hangfire and return the app job summary.
- Use `Ebee.Cloudflare.R2` for Cloudflare R2 access.
- Exposed endpoints:
  - `POST /api/r2/inventory`
  - `GET /api/r2/inventory/reciters`
  - `GET /api/r2/inventory/unmatched`
  - `GET /api/jobs/{jobId}`

Important note from exploration:

- The old uploader stores objects as `quran/{normalized-reciter}/{surah}.mp3`.
- My exploratory R2 list attempt found local secret keys, but the request returned `401 Unauthorized`. Before this phase can be verified, the active token needs list permission for the bucket.

Exit criteria:

- The app can report current reciters in R2 and available surahs per reciter without downloading anything.

## Phase 4 - QuranicAudio Catalog Scrape

Status: implemented.

Purpose:

Discover the current public site catalog from source pages rather than relying on hard-coded slugs.

Confirmed site observations:

- The QuranicAudio homepage exposes reciter links.
- Reciter pages expose direct `https://download.quranicaudio.com/quran/...` links per available surah.
- Some collections are partial by design.
- The sample pages were:
  - `quran/8`: Ali Abdur-Rahman al-Huthaify, 114 downloads.
  - `quran/170`: Farman Shawani, 114 downloads.
  - `quran/119`: Muhammad Khaleel, 64 downloads.
  - `quran/97`: Yasser ad-Dussary, 114 downloads.

Implemented behavior:

- Fetch homepage.
- Extract reciter IDs, display names, and page URLs.
- Fetch each reciter page with a respectful delay and low concurrency.
- Extract direct download URLs, surah numbers, names, duration text, and source extension.
- Upsert catalog data into SQL Server.
- Mark reciters as complete or partial based on discovered surahs.
- Enqueue catalog sync through Hangfire and record durable job events.
- Parse HTML with `HtmlAgilityPack`.
- Continue syncing other reciters when an individual reciter page fails, and record the failed reciter in job events.

Endpoints:

- `POST /api/catalog/sync`
- `GET /api/catalog/reciters`
- `GET /api/catalog/reciters/{id}`
- `GET /api/catalog/missing-from-r2`

Exit criteria:

- The app can compare QuranicAudio catalog entries against the R2 inventory and identify what is not yet in the bucket.

## Phase 5 - Download Missing Audio

Status: implemented.

Purpose:

Download only files that are missing from R2 and not already present locally.

Implemented behavior:

- Select candidates from the catalog/R2 comparison.
- Store files under the gitignored local runtime root.
- Preserve original source extension when downloading.
- Skip existing non-empty local files.
- Use bounded concurrency and retry with backoff.
- Record every file status in SQL Server.
- Never overwrite a manually replaced file unless explicitly requested.
- Enqueue download work through Hangfire.
- Write downloads through temporary files before moving them into the final local audio path.
- Mark catalog files as `ExistsInR2` or `MissingFromR2` during candidate selection.
- Record failed downloads as durable job events with reciter, surah, and file identifiers.

Endpoints:

- `POST /api/downloads`
- `POST /api/reciters/{normalizedName}/downloads`
- `GET /api/downloads/{jobId}`

Exit criteria:

- Missing files are downloaded locally, and failures are visible as data, not just logs.

## Phase 6 - Local Audio Validation

Status: implemented.

Purpose:

Separate "downloaded" from "safe to upload".

Validation rules:

- Local file exists.
- File length is greater than zero.
- File extension is `.mp3`.
- File has an MP3-compatible signature or recognizable MP3 frame/header.
- Optional future check: duration can be read by a metadata library.

Important constraint:

- Do not convert files.
- Do not repair files.
- Do not rename or replace bad files automatically.
- Mark bad files and let manual replacement happen outside the app.

Statuses:

- `Pending`
- `ValidMp3`
- `MissingLocalFile`
- `EmptyFile`
- `NonMp3Extension`
- `InvalidMp3Header`
- `UnreadableFile`

Endpoints:

- `POST /api/validation/run`
- `GET /api/validation/issues`
- `PATCH /api/files/{id}/manual-status`

Implemented behavior:

- Validate downloaded or manually supplied local files through Hangfire.
- Resolve expected local paths from configured storage when `LocalPath` is not already set.
- Classify local files as `ValidMp3`, `MissingLocalFile`, `EmptyFile`, `NonMp3Extension`, `InvalidMp3Header`, or `UnreadableFile`.
- Mark valid files missing from R2 as `UploadReady`.
- Keep invalid files missing from R2 so they remain visible for manual correction.
- Allow manual metadata updates without modifying files on disk.
- Restrict manually supplied local paths to the configured audio root.

Exit criteria:

- The app produces a clear list of files that need manual correction before upload.

## Phase 7 - Upload Validated Missing Files

Status: implemented.

Purpose:

Upload only known-good local MP3 files that are absent from R2.

Implemented behavior:

- Re-check object existence before upload.
- Require validation status `ValidMp3`.
- Upload with content type `audio/mpeg`.
- Use key shape `quran/{normalized-reciter}/{surah-number}.mp3`.
- Record uploaded, skipped, and failed counts.
- Avoid bucket deletes or moves in this phase.
- Enqueue upload work through Hangfire.
- Select only files marked `UploadReady`.
- Mark existing R2 objects as skipped and update local remote status.
- Update parsed `RemoteObjects` metadata after upload or skip so reports can reflect the latest known state.
- Keep upload failures visible in durable job events with reciter, surah, and file identifiers.

Endpoints:

- `POST /api/uploads`
- `POST /api/reciters/{normalizedName}/uploads`
- `GET /api/uploads/{jobId}`

Exit criteria:

- Valid local MP3 files are uploaded to R2, and the resulting remote inventory can be refreshed.

## Phase 8 - Review Reports and Manual Workflow

Purpose:

Make the one-time manual correction work pleasant and hard to mess up.

Planned reports:

- Reciters missing from R2.
- Partial reciters on source site.
- Files downloaded but invalid.
- Files missing locally.
- Files ready to upload.
- Files uploaded successfully.

Possible endpoints:

- `GET /api/reports/summary`
- `GET /api/reports/issues`
- `GET /api/reports/ready-to-upload`

Exit criteria:

- You can use the API to drive the manual fix-and-upload workflow without reading logs.

## Phase 9 - Optional Cleanup Tools

Purpose:

Keep risky operations separate from the core workflow.

Possible tools:

- Move misplaced R2 objects, similar to the old `QuranAudioMoveService`.
- Reconcile duplicate local files.
- Export CSV reports.
- Prune old job events.

Guardrails:

- No delete or move behavior should be added until explicitly reviewed.
- Any destructive operation should have dry-run support.
