namespace QuranAudioManager.Storage;

public sealed record RuntimeStoragePaths(
    string DataRoot,
    string AudioRoot,
    string DatabasePath);
