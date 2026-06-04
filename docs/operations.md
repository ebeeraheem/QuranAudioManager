# Operational Notes

## Expected Workflow

1. Configure R2 credentials and local runtime paths.
2. Run R2 inventory.
3. Run QuranicAudio catalog sync.
4. Review reciters missing from R2.
5. Download missing files locally.
6. Run validation.
7. Manually fix any invalid or missing files.
8. Re-run validation.
9. Upload only validated files.
10. Refresh R2 inventory and review summary.

## Git Safety

Large files should never be committed.

The project `.gitignore` excludes:

- `data/`
- `downloads/`
- `output/`
- `staging/`
- Local database artifact files
- local appsettings and secret files

## Credentials

Use user-secrets or local-only appsettings for:

- `R2:AccountId`
- `R2:AccessKeyId`
- `R2:SecretAccessKey`
- `R2:BucketName`
- `R2:ServiceUrl` if needed

The app should never print credential values in logs, job events, or API responses.

Example local setup:

```powershell
dotnet user-secrets set "R2:AccountId" "<account-id>"
dotnet user-secrets set "R2:AccessKeyId" "<access-key-id>"
dotnet user-secrets set "R2:SecretAccessKey" "<secret-access-key>"
dotnet user-secrets set "R2:BucketName" "<bucket-name>"
```

`GET /api/health` reports whether credentials are configured, but it does not return credential values.

## Runtime Paths

Default local storage paths are:

- `data/`
- `data/audio/`

Relative paths are resolved from the app content root. Absolute paths can be supplied through configuration if the runtime data should live outside the repository.

Runtime data uses lowercase `data/`. Source files for EF Core live under `Persistence/` to avoid case-insensitive `Data`/`data` confusion on Windows.

The app creates missing runtime directories at startup. It does not create, migrate, or update the SQL Server database automatically.

## Logging

The app should use Serilog for structured application logs.

Logging rules:

- Log operational diagnostics with structured properties, such as job ID, reciter name, surah number, and file ID.
- Do not log credential values, signed URLs, secrets, or full secret-bearing configuration.
- Keep Serilog operational logs separate from durable `JobEvents`.
- Console logging is enough for early development.
- If file logging is enabled, write logs under a gitignored runtime folder such as `data/logs/`.

## Background Jobs

The app should use Hangfire for background job scheduling and execution.

Hangfire should handle:

- Running long operations outside HTTP requests.
- Retry behavior for transient failures.
- Worker coordination and job execution state.

The app should still store user-facing job summaries and events in SQL Server. Hangfire's internal job state should not replace the app-level `Jobs` and `JobEvents` reporting model.

Hangfire uses the same SQL Server database as app data:

- `ConnectionStrings:QuranAudioManager`

The Hangfire Dashboard should remain disabled, local-only, or protected until authentication is deliberately added.

Persistence services should use EF Core `DbContext` directly. Do not add repository or unit-of-work wrappers around EF Core.

## Database Migrations

Migrations may be generated with `dotnet ef migrations add`, but the app must not apply migrations or otherwise update the database at startup.

Database updates are manual review steps:

- Generate the migration.
- Review the generated migration.
- Apply it manually only after review.

Do not call `MigrateAsync()`, `Migrate()`, `EnsureCreated()`, or similar startup database update APIs from application startup code.

Hangfire SQL Server schema preparation is disabled at startup. Review and apply the required Hangfire SQL Server schema manually before running background jobs.

## R2 Permissions Needed

The token should be able to:

- List bucket objects.
- Read object metadata.
- Upload objects.

Delete and move permissions are not needed for the main workflow.

R2 access uses the `Ebee.Cloudflare.R2` package. Inventory runs through Hangfire and writes parsed objects to the app SQL Server database.

## Catalog Sync

QuranicAudio catalog sync runs through Hangfire and writes reciters and discovered file metadata to SQL Server.

The scraper should:

- Use `HtmlAgilityPack` for HTML parsing.
- Use the configured QuranicAudio base URL and User-Agent.
- Respect configured catalog concurrency, delay, timeout, and retry settings.
- Store direct download URLs from the page rather than guessing source URLs.

## Missing Audio Downloads

Missing audio downloads run through Hangfire and write files under `data/audio/`.

Use:

- `POST /api/downloads` to queue missing downloads for all catalog reciters.
- `POST /api/reciters/{normalizedName}/downloads` to queue missing downloads for one reciter.
- `GET /api/downloads/{jobId}` to inspect download job status and durable events.

The downloader compares catalog files with parsed R2 inventory, marks remote status in SQL Server, skips non-empty local files, writes through temporary files, and records failures as data.

## Local Audio Validation

Local audio validation runs through Hangfire and updates file readiness in SQL Server.

Use:

- `POST /api/validation/run` to queue validation for downloaded or manually supplied local files.
- `GET /api/validation/issues` to list files that are missing, invalid, unreadable, or still pending.
- `PATCH /api/files/{id}/manual-status` to update metadata after manual correction.

The validator checks existence, non-empty length, `.mp3` extension, and an MP3-compatible ID3 or frame header. It does not convert, repair, rename, delete, or overwrite local files. Manually supplied local paths must resolve under the configured audio root.

## Validated Audio Uploads

Validated audio uploads run through Hangfire and use `Ebee.Cloudflare.R2`.

Use:

- `POST /api/uploads` to queue uploads for all `UploadReady` files.
- `POST /api/reciters/{normalizedName}/uploads` to queue uploads for one reciter.
- `GET /api/uploads/{jobId}` to inspect upload job status and durable events.

The uploader requires `ValidationStatus = ValidMp3` and `RemoteStatus = UploadReady`, re-checks R2 before each upload, uploads with `audio/mpeg`, skips objects that already exist, and never deletes or moves bucket objects.

## Manual Fix Policy

The app should report issues, not fix them.

Examples:

- Non-MP3 extension: mark it.
- Empty file: mark it.
- Corrupt MP3 header: mark it.
- Missing file: mark it.

Manual replacement can happen in the local data folder. After replacement, run validation again.

## Source Site Policy Reminder

QuranicAudio says files may be downloaded and used for personal use free of charge, but not for commercial purposes. The app should therefore be designed for respectful personal synchronization:

- Low request concurrency.
- Clear User-Agent.
- Retry with backoff.
- No aggressive crawling.
- No repeated download of files already present.

## Remaining Review Checklist

- Confirm project name: `QuranAudioManager`.
- Confirm local data root.
- Confirm R2 key prefix remains `quran`.
- Confirm normalized reciter naming policy.
- Confirm whether to include partial reciters automatically.
- Confirm whether reports should be JSON only or also export CSV.
