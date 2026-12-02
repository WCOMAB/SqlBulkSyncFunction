namespace SqlBulkSyncFunction.Models.Schema;

/// <summary>
/// How the <c>#ChangeSet</c> temp table is populated before a configured source query runs.
/// </summary>
public enum ChangeSetMode
{
    /// <summary>Created but left empty (used to validate the query and discover its result columns).</summary>
    Empty,

    /// <summary>Inserted / updated primary keys from <c>CHANGETABLE(CHANGES ...)</c> since the target version.</summary>
    Changes,

    /// <summary>All primary keys from the source table (seed / full sync).</summary>
    All
}
