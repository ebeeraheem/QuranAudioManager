# Data Model

SQL Server stores workflow state. Large audio files stay on disk under `data/audio/`.

## Tables

- `Reciters`: QuranicAudio reciter collections and normalized names.
- `RecitationFiles`: discovered source files, local path/status, validation status, remote status, timestamps, and last error.
- `R2StructureScans`: stored JSON snapshots from completed live R2 bucket scans.
- `Jobs`: app-level job summaries linked to Hangfire job IDs, including partial-recitation selection and cancellation requests.
- `JobEvents`: durable workflow events for API review.

## Statuses

`LocalFileStatus`:

- `NotPlanned`
- `Planned`
- `Downloaded`
- `SkippedExisting`
- `DownloadFailed`

`ValidationStatus`:

- `Pending`
- `ValidMp3`
- `MissingLocalFile`
- `EmptyFile`
- `NonMp3Extension`
- `InvalidMp3Header`
- `UnreadableFile`

`RemoteStatus`:

- `Unknown`
- `ExistsInR2`
- `MissingFromR2`
- `Uploaded`
- `UploadFailed`

`JobType`:

- `CatalogSync`
- `Download`
- `Upload`
- `R2Metadata`
- `R2StructureScan`
- `R2ReciterDelete`

History-only job types retained for old rows:

- `R2Inventory`
- `Validation`
