# Data Model

This is the proposed SQLite model for review. Names can change once implementation begins.

## Reciters

Stores one row per QuranicAudio reciter collection.

Fields:

- `Id`
- `SourceSiteId`
- `DisplayName`
- `NormalizedName`
- `SourcePageUrl`
- `CollectionKind`
- `DiscoveredSurahCount`
- `FirstSeenAtUtc`
- `LastSeenAtUtc`

Notes:

- `SourceSiteId` corresponds to URLs such as `https://quranicaudio.com/quran/97`.
- `NormalizedName` should be stable and used for local folders and R2 keys.
- `CollectionKind` can distinguish complete, partial, taraweeh, non-Hafs, translation, or unknown collections later.

## RecitationFiles

Stores one row per discovered reciter/surah file.

Fields:

- `Id`
- `ReciterId`
- `SurahNumber`
- `SurahName`
- `DurationText`
- `SourceDownloadUrl`
- `SourceExtension`
- `LocalPath`
- `LocalStatus`
- `ValidationStatus`
- `RemoteStatus`
- `LastDownloadedAtUtc`
- `LastValidatedAtUtc`
- `LastUploadedAtUtc`
- `ErrorMessage`

Suggested unique constraint:

- `ReciterId`, `SurahNumber`, `SourceDownloadUrl`

Why include `SourceDownloadUrl`:

- Some collections may not map cleanly to a single slug.
- Direct page links are more reliable than constructing URLs.

## RemoteObjects

Stores objects currently seen in R2.

Fields:

- `Id`
- `BucketName`
- `Key`
- `KeyPrefix`
- `ParsedReciterName`
- `ParsedSurahNumber`
- `SizeBytes`
- `ETag`
- `LastModifiedAtUtc`
- `InventorySeenAtUtc`
- `ParseStatus`

Parse statuses:

- `Parsed`
- `UnexpectedPrefix`
- `UnexpectedFileName`
- `UnexpectedExtension`
- `Unrecognized`

## Jobs

Stores app-level long-running operation state.

Hangfire will own scheduling, execution, retry, and worker state. This table should store the user-facing workflow summary and link back to Hangfire when applicable.

Fields:

- `Id`
- `HangfireJobId`
- `Type`
- `Status`
- `RequestedReciterName`
- `TotalCount`
- `SucceededCount`
- `SkippedCount`
- `FailedCount`
- `CreatedAtUtc`
- `StartedAtUtc`
- `CompletedAtUtc`
- `ErrorMessage`

Job types:

- `R2Inventory`
- `CatalogSync`
- `Download`
- `Validation`
- `Upload`

Job statuses:

- `Queued`
- `Running`
- `Completed`
- `Failed`
- `Cancelled`

## JobEvents

Stores job workflow events that survive restarts.

These are durable workflow events intended for API reports and manual review. Serilog remains the operational logging system for diagnostics.

Fields:

- `Id`
- `JobId`
- `CreatedAtUtc`
- `Severity`
- `Message`
- `RelatedReciterName`
- `RelatedSurahNumber`
- `RelatedFileId`

## File State Suggestions

Local status:

- `NotPlanned`
- `Planned`
- `Downloaded`
- `SkippedExisting`
- `DownloadFailed`

Validation status:

- `Pending`
- `ValidMp3`
- `MissingLocalFile`
- `EmptyFile`
- `NonMp3Extension`
- `InvalidMp3Header`
- `UnreadableFile`

Remote status:

- `Unknown`
- `ExistsInR2`
- `MissingFromR2`
- `UploadReady`
- `Uploaded`
- `UploadFailed`

## Normalization Notes

The old apps used normalized names such as:

- `mishari-rashid-al-afasy`
- `abdur-rahman-as-sudais`
- `yasser-ad-dussary`

The new app should normalize from display names but allow manual overrides. Manual overrides matter because R2 keys should remain stable even if QuranicAudio display names change punctuation or transliteration.
