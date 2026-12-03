namespace SqlBulkSyncFunction.Models.Job;

/// <summary>
/// Opt-in query stored as a blob in the <see cref="Constants.Containers.SyncJobConfig"/> container instead of inline configuration.
/// </summary>
public record SyncJobConfigQueryBlob
{
    /// <summary>Blob name (path) within the <see cref="Constants.Containers.SyncJobConfig"/> container.</summary>
    public string Path { get; init; }

    /// <summary>Required SHA-512 hash of the blob's raw bytes, as 128 hex characters (case-insensitive).</summary>
    public string Sha512 { get; init; }
}
