# QuranAudioManager Docs

QuranAudioManager syncs QuranicAudio recitations into Cloudflare R2 with a reviewable local workflow:

1. Sync the QuranicAudio catalog.
2. Download catalog files missing from R2.
3. Upload validated local files.
4. Update the bucket-root `reciters.json` from complete live R2 recitations.

Long-running write operations use Hangfire. Job status reads and cancellation requests are immediate API operations.

## Documents

- [Architecture](architecture.md)
- [Data Model](data-model.md)
- [Operations](operations.md)
- [Phase Status](phase-plan.md)
