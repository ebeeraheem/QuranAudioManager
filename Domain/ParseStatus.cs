namespace QuranAudioManager.Domain;

public enum ParseStatus
{
    Parsed,
    UnexpectedPrefix,
    UnexpectedFileName,
    UnexpectedExtension,
    Unrecognized
}
