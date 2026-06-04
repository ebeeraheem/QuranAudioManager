namespace QuranAudioManager.Configuration;

public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    public string DataRoot { get; init; } = "data";

    public string AudioRoot { get; init; } = "data/audio";
}
