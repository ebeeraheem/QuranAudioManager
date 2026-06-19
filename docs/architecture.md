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

- `POST /api/catalog/sync`
- `POST /api/downloads`
- `POST /api/reciters/{normalizedName}/downloads`
- `POST /api/uploads`
- `POST /api/reciters/{normalizedName}/uploads`
- `POST /api/r2/metadata/reciters`
- `POST /api/r2/structure/scan`
- `DELETE /api/r2/reciters/{normalizedName}`
- `POST /api/r2/maintenance/move-from-legacy-prefix?dryRun=false`

Download concurrency is enforced across all running download jobs through `QuranicAudio:DownloadConcurrency`. Upload concurrency is enforced across all running upload jobs through `R2:UploadConcurrency`.

## Immediate Operations

These operations run inline:

- Job status reads and cooperative cancellation requests.
- Catalog reads.
- R2 reciter delete dry runs.
- R2 legacy prefix move dry runs.
- Latest stored R2 structure scan reads.

## Safety Rules

- Delete or move R2 objects only through explicit R2 maintenance or reciter delete endpoints.
- Do not overwrite non-empty local audio files during download.
- Upload only local files that validate as MP3 and are not already live in R2.
- Back up the current root `reciters.json` locally before replacing it in R2.
- Keep secrets out of logs, job events, and API responses.
