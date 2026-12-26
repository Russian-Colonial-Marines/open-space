namespace Content.Arcane.Server.NanoGallery;

/// <summary>
/// At pool capacity, owners retain reachable originals without reverse system dependencies.
/// </summary>
[ByRefEvent]
internal readonly record struct PdaMediaRetentionQueryEvent(HashSet<Guid> Candidates)
{
    internal bool HasCandidates => Candidates.Count != 0;

    internal void Retain(Guid? image)
    {
        if (image is { } id)
            Candidates.Remove(id);
    }
}
