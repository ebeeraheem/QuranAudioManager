namespace QuranAudioManager.Domain;

public enum RemoteStatus
{
    Unknown,
    ExistsInR2,
    MissingFromR2,
    UploadReady,
    Uploaded,
    UploadFailed
}
