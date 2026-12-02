using System;

namespace SqlBulkSyncFunction.Models.Schema;

/// <summary>
/// Thrown when a configured custom source query (<c>SourceQueryTables</c> / <c>SeedSourceQueryTables</c>) fails validation.
/// Only the affected table is skipped; other tables in the job still sync.
/// </summary>
public class SourceQueryValidationException : InvalidOperationException
{
    /// <summary>Table scope label (<c>{Source} to {Target}</c>).</summary>
    public string TableScope { get; }

    public SourceQueryValidationException(string tableScope, string message, Exception innerException = null)
        : base(string.Concat(tableScope, " (SourceQuery): ", message), innerException)
        => TableScope = tableScope;
}
