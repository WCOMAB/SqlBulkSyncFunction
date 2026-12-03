namespace SqlBulkSyncFunction.Models.Job;

/// <summary>
/// Reference to a query stored as a blob, verified against <paramref name="Sha512"/> before use.
/// </summary>
/// <param name="Path">Blob name (path) within the <see cref="Constants.Containers.SyncJobConfig"/> container; <c>null</c> when not configured (fails validation).</param>
/// <param name="Sha512">SHA-512 hash of the blob's raw bytes as hex; <c>null</c> when not configured (fails validation).</param>
public record SyncJobQueryBlob(
    string Path,
    string Sha512
    );
