using System.Threading;
using System.Threading.Tasks;
using SqlBulkSyncFunction.Models.Job;

namespace SqlBulkSyncFunction.Services;

/// <summary>
/// Resolves opt-in blob-stored queries of a sync table into their inline query fields.
/// </summary>
public interface ISourceQueryBlobResolver
{
    /// <summary>
    /// Downloads (once per path and hash), verifies and fills in every blob-stored query of <paramref name="table"/>.
    /// </summary>
    /// <returns>The table with queries resolved and blob references cleared; the same instance when it has none.</returns>
    /// <exception cref="Models.Schema.SourceQueryValidationException">A blob reference is invalid, missing, unreadable or fails verification.</exception>
    Task<SyncJobTable> ResolveAsync(SyncJobTable table, CancellationToken cancellationToken);
}
