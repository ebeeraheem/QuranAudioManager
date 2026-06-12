# Architecture

## Runtime

- .NET minimal API.
- SQL Server through EF Core `QuranAudioManagerDbContext`.
- Hangfire with SQL Server storage using the same app database.
- Serilog for structured operational logs.
- Cloudflare R2 via `Ebee.Cloudflare.R2`.
- Local files under `data/audio/`.

EF Core is used directly. Do not add repository or unit-of-work wrappers. The app creates runtime folders only; it must not migrate, create, or update the database schema at startup.

## Background Jobs

These operations stay as Hangfire jobs:

- `POST /api/r2/inventory`
- `POST /api/catalog/sync`
- `POST /api/downloads`
- `POST /api/reciters/{normalizedName}/downloads`
- `POST /api/validation/run`
- `POST /api/uploads`
- `POST /api/reciters/{normalizedName}/uploads`

Download concurrency is enforced across all running download jobs through `QuranicAudio:DownloadConcurrency`. Upload concurrency is enforced across all running upload jobs through `R2:UploadConcurrency`.

## Immediate Operations

These operations run inline:

- Job status reads and cooperative cancellation requests.
- Catalog and R2 inventory reports.
- Root `reciters.json` metadata updates from live R2 objects.
- Validation issue reads.
- Manual file metadata updates.
- Review reports.

## Safety Rules

- Do not delete or move R2 objects.
- Do not overwrite non-empty local audio files during download.
- Do not convert, repair, rename, or delete local files during validation.
- Upload only `ValidMp3` files marked `UploadReady`.
- Back up the current root `reciters.json` locally before replacing it in R2.
- Keep secrets out of logs, job events, and API responses.
