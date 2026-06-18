# Operations

## Configuration

Set R2 secrets with user-secrets or local-only configuration:

```powershell
dotnet user-secrets set "R2:AccountId" "<account-id>"
dotnet user-secrets set "R2:AccessKeyId" "<access-key-id>"
dotnet user-secrets set "R2:SecretAccessKey" "<secret-access-key>"
dotnet user-secrets set "R2:BucketName" "<bucket-name>"
```

Main settings:

- `ConnectionStrings:QuranAudioManager`
- `Storage:DataRoot`
- `Storage:AudioRoot`
- `R2:KeyPrefix`
- `R2:UploadConcurrency`
- `QuranicAudio:*`

## Database

Generate migrations for review only. Apply database updates manually.

Do not call `MigrateAsync()`, `Migrate()`, `EnsureCreated()`, or similar startup database update APIs. Hangfire SQL Server schema preparation is also disabled at startup.

## Workflow

1. `POST /api/catalog/sync`
2. `GET /api/catalog/reciters`
3. `POST /api/downloads`
4. `POST /api/uploads`
5. `POST /api/r2/metadata/reciters`

Use `GET /api/jobs/{jobId}` for any job status. Use `GET /api/jobs`, `GET /api/jobs/running`, and `POST /api/jobs/{jobId}/stop` to list, inspect, and cooperatively stop jobs.

By default, `POST /api/downloads` and `POST /api/uploads` only process complete 114-surah recitations. Pass `includePartialRecitations=true` to include partial recitations. Reciter-specific routes process the requested reciter.

## R2 Reciters Metadata

`POST /api/r2/metadata/reciters` queues a Hangfire job that updates the bucket-root `reciters.json`.

The operation:

- Fetches the current `reciters.json` directly from R2.
- Saves its original bytes under `data/reciters-json-backups/`.
- Lists live R2 objects and identifies reciter folders containing every canonical file from `001.mp3` through `114.mp3`.
- Preserves all existing reciter entries and appends newly complete reciters.
- Uses the catalog database only to resolve display names for new entries. Missing names fall back to a title-cased folder ID and produce a warning log.
- Sets `photo_url` to `null` only for new entries.
- Updates `updated_at` and uploads the file back to R2.

The update aborts before upload when the remote JSON is invalid or the local backup cannot be created. Backups are retained until manually removed.
