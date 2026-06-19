namespace QuranAudioManager.Domain;

public enum JobType
{
    R2Inventory,
    CatalogSync,
    Download,
    Validation,
    Upload,
    R2Metadata,
    R2StructureScan,
    R2ReciterDelete,
    [Obsolete("Retained for historical job rows only.")]
    R2LegacyPrefixMove
}
