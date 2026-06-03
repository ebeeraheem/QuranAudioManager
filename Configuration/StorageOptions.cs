namespace QuranAudioManager.Configuration;

public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    public string DataRoot { get; init; } = "data";

    public string AudioRoot { get; init; } = "data/audio";

    public string DatabasePath { get; init; } = "data/quran-audio-manager.db";
}
