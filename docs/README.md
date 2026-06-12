# QuranAudioManager Docs

QuranAudioManager syncs QuranicAudio recitations into Cloudflare R2 with a reviewable local workflow:

1. Inventory R2.
2. Sync the QuranicAudio catalog.
3. Download files missing from R2.
4. Validate local MP3 files.
5. Upload validated files.
6. Update the bucket-root `reciters.json` from complete live R2 recitations.
7. Review summary, issue, ready-to-upload, and uploaded-file reports.

Long-running write operations use Hangfire. Read-only reports, status reads, health checks, and manual metadata updates are immediate API operations.

## Documents

- [Architecture](architecture.md)
- [Data Model](data-model.md)
- [Operations](operations.md)
- [Phase Status](phase-plan.md)
