namespace QuranAudioManager.Domain;

public enum ValidationStatus
{
    Pending,
    ValidMp3,
    MissingLocalFile,
    EmptyFile,
    NonMp3Extension,
    InvalidMp3Header,
    UnreadableFile
}
