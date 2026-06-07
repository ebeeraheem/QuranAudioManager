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

1. `POST /api/r2/inventory`
2. `POST /api/catalog/sync`
3. `GET /api/catalog/missing-from-r2`
4. `POST /api/downloads`
5. `POST /api/validation/run`
6. `GET /api/validation/issues`
7. Manually fix files under `data/audio/` if needed.
8. `POST /api/validation/run`
9. `GET /api/reports/ready-to-upload`
10. `POST /api/uploads`
11. `GET /api/reports/summary`

Use `GET /api/jobs/{jobId}` for any job status. Use `GET /api/jobs`, `GET /api/jobs/running`, and `POST /api/jobs/{jobId}/stop` to list, inspect, and cooperatively stop jobs.

By default, `POST /api/downloads` and `POST /api/uploads` only process complete 114-surah recitations. Pass `includePartialRecitations=true` to include partial recitations. Reciter-specific routes process the requested reciter.

## Reports

- `GET /api/reports/summary`
- `GET /api/reports/issues`
- `GET /api/reports/ready-to-upload`
- `GET /api/reports/uploaded`

Large report endpoints return reciter-level summaries. Use these drill-down routes for file-level rows:

- `GET /api/reciters/{normalizedName}/catalog/missing-from-r2`
- `GET /api/reciters/{normalizedName}/r2/inventory`
- `GET /api/reciters/{normalizedName}/validation/issues`
- `GET /api/reciters/{normalizedName}/reports/issues`
- `GET /api/reciters/{normalizedName}/reports/ready-to-upload`
- `GET /api/reciters/{normalizedName}/reports/uploaded`

Reports are immediate read operations.
