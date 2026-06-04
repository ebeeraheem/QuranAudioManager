namespace QuranAudioManager.Storage;

public interface ILocalStoragePaths
{
    RuntimeStoragePaths GetRuntimePaths();

    string GetAudioFilePath(string normalizedReciterName, int surahNumber, string extension);

    void EnsureRuntimeDirectories();
    void ValidateDatabase();
}
