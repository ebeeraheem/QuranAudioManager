using Ebee.Cloudflare.R2.Objects.Models;

namespace QuranAudioManager.R2;

public sealed record R2ObjectSummary(
    string Key,
    long SizeBytes,
    string? ETag,
    DateTimeOffset? LastModifiedAtUtc)
{
    public static R2ObjectSummary FromObjectInfo(R2ObjectInfoResponse remoteObject)
    {
        return new R2ObjectSummary(
            remoteObject.Key,
            remoteObject.Size ?? 0,
            remoteObject.ETag,
            remoteObject.LastModified);
    }
}
