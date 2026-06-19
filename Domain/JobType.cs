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
    R2LegacyPrefixMove
}
