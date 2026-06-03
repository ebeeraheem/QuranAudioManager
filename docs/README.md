# QuranAudioManager Planning Docs

This project is the unified replacement for the earlier `QuranScraper` and `QuranUploader` minimal APIs.

The goal is to manage the full lifecycle in one place:

1. Inspect the existing Cloudflare R2 bucket inventory.
2. Scrape QuranicAudio.com reciter and surah download metadata.
3. Download only missing recitations into a persistent local folder.
4. Validate local audio files without converting or repairing them.
5. Upload only validated missing objects to R2.

No implementation beyond the initial minimal API scaffold is intended yet. These docs describe the planned phases for review before coding begins.

## Documents

- [Phase Plan](phase-plan.md)
- [Architecture](architecture.md)
- [Data Model](data-model.md)
- [Operational Notes](operations.md)
