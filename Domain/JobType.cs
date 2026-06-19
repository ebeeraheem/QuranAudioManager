namespace QuranAudioManager.Domain;

public enum JobType
{
    [Obsolete("Retained for historical job rows only.")]
    R2Inventory,
    CatalogSync,
    Download,
    [Obsolete("Retained for historical job rows only.")]
    Validation,
    Upload,
    R2Metadata,
    R2StructureScan,
    R2ReciterDelete
}
