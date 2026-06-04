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

Use `GET /api/jobs/{jobId}` for any job status.

## Reports

- `GET /api/reports/summary`
- `GET /api/reports/issues`
- `GET /api/reports/ready-to-upload`
- `GET /api/reports/uploaded`

Reports are immediate read operations.
