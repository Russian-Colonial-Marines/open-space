namespace Content.Arcane.Shared.Photography;

[Serializable, NetSerializable]
public sealed class ScenePhotoAuditRequest(int round, Guid id, long attempt) : EntityEventArgs
{
    public readonly int Round = round;
    public readonly Guid Id = id;
    public readonly long Attempt = attempt;
}

[Serializable, NetSerializable]
public enum ScenePhotoAuditStatus : byte
{
    Ok,
    Missing,
    RetryLater,
}

[Serializable, NetSerializable]
public sealed class ScenePhotoAuditResponse(
    Guid id,
    long attempt,
    byte[]? pixels,
    ScenePhotoAuditStatus status = ScenePhotoAuditStatus.Ok,
    TimeSpan retryAfter = default) : EntityEventArgs
{
    public readonly Guid Id = id;
    public readonly long Attempt = attempt;
    public readonly byte[]? Pixels = pixels;
    public readonly ScenePhotoAuditStatus Status = status;
    public readonly TimeSpan RetryAfter = retryAfter;
}

public static class ScenePhotoAuditReference
{
    public const string IdKey = "scene-photo-id";
    public const string PixelsKey = "scene-photo-rgb";

    public static string Search(Guid id) => $"(photo shot {id:N})";

    public static bool TryFind(string message, out int round, out Guid id)
    {
        round = 0;
        id = default;
        const string marker = " [photo ";
        if (!message.EndsWith(']'))
            return false;

        var index = message.LastIndexOf(marker, StringComparison.Ordinal);
        if (index < 0)
            return false;

        var reference = message.AsSpan(index + marker.Length, message.Length - index - marker.Length - 1);
        var colon = reference.IndexOf(':');
        return colon > 0 && reference.Length - colon - 1 == 32 &&
               int.TryParse(reference[..colon], out round) && round >= 0 &&
               Guid.TryParseExact(reference[(colon + 1)..], "N", out id) && id != Guid.Empty;
    }
}
