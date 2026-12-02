using System;
using System.Linq;
using SqlBulkSyncFunction.Helpers;
using SqlBulkSyncFunction.Models.Schema;
using Xunit;

namespace SqlBulkSyncFunction.Tests;

public class SourceQueryValidationTests
{
    private const string Scope = "source.[Test] to target.[Test]";

    [Fact]
    public void ValidNamesAreReturned()
        => Assert.Equal(["Id", "Name"], SchemaExtensions.ValidateResultColumnNames(["Id", "Name"], Scope, "SourceQuery"));

    [Fact]
    public void NoColumnsThrows()
        => Assert.Throws<SourceQueryValidationException>(() => SchemaExtensions.ValidateResultColumnNames([], Scope, "SourceQuery"));

    [Fact]
    public void UnnamedExpressionThrows()
    {
        var ex = Assert.Throws<SourceQueryValidationException>(
            () => SchemaExtensions.ValidateResultColumnNames(["Id", ""], Scope, "SourceQuery")
            );
        Assert.Contains("must be named", ex.Message, StringComparison.Ordinal);
        Assert.Equal(Scope, ex.TableScope);
    }

    [Fact]
    public void DuplicateNamesThrowCaseInsensitive()
    {
        var ex = Assert.Throws<SourceQueryValidationException>(
            () => SchemaExtensions.ValidateResultColumnNames(["Id", "id"], Scope, "SourceQuery")
            );
        Assert.Contains("duplicate", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolvedColumnsUseTargetMetadataAndOrder()
    {
        var target = TestData.IdentityKeyColumns();

        var resolved = SchemaExtensions.ResolveSourceQueryColumns(Scope, "target.[Test]", ["created", "ID"], target, []);

        Assert.Equal(["Id", "Created"], resolved.Select(column => column.Name));
        Assert.Same(target[0], resolved[0]);
    }

    [Fact]
    public void CalculatedColumnMappedByAliasIsAccepted()
    {
        // e.g. SELECT t.[Id], 1 AS [C] ... maps the literal to target column C.
        var resolved = SchemaExtensions.ResolveSourceQueryColumns(Scope, "target.[Test]", ["A", "B", "C"], TestData.CompositeKeyColumns(), []);

        Assert.Equal(3, resolved.Length);
    }

    [Fact]
    public void UnknownTargetColumnThrows()
    {
        var ex = Assert.Throws<SourceQueryValidationException>(
            () => SchemaExtensions.ResolveSourceQueryColumns(Scope, "target.[Test]", ["Id", "Nope"], TestData.IdentityKeyColumns(), [])
            );
        Assert.Contains("Nope", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingPrimaryKeyThrows()
    {
        var ex = Assert.Throws<SourceQueryValidationException>(
            () => SchemaExtensions.ResolveSourceQueryColumns(Scope, "target.[Test]", ["A", "C"], TestData.CompositeKeyColumns(), [])
            );
        Assert.Contains("primary key", ex.Message, StringComparison.Ordinal);
        Assert.Contains("B", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingRequiredTargetColumnThrows()
    {
        var ex = Assert.Throws<SourceQueryValidationException>(
            () => SchemaExtensions.ResolveSourceQueryColumns(Scope, "target.[Test]", ["Id", "Description"], TestData.IdentityKeyColumns(), ["Created"])
            );
        Assert.Contains("NOT NULL without a default", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Created", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExceptionIsInvalidOperationExceptionWithScope()
    {
        var ex = new SourceQueryValidationException(Scope, "boom");

        Assert.IsAssignableFrom<InvalidOperationException>(ex);
        Assert.Equal($"{Scope} (SourceQuery): boom", ex.Message);
    }
}
