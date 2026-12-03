using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using SqlBulkSyncFunction.Helpers;
using SqlBulkSyncFunction.Models.Job;
using SqlBulkSyncFunction.Models.Schema;
using Xunit;

namespace SqlBulkSyncFunction.Tests;

public class QueryBlobIntegrityTests
{
    private const string Scope = "source.[Test] to target.[Test]";
    private const string Path = "SyncJobsConfig/Jobs/Job/Tables/Test/SourceQuery.sql";
    private const string Query = "SELECT cs.[Id] FROM #ChangeSet AS cs";

    internal static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    internal static string Sha512(byte[] content) => Convert.ToHexString(SHA512.HashData(content));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MatchingHashIsAcceptedInEitherCase(bool lowerCase)
    {
        var content = Bytes(Query);
        var sha512 = lowerCase ? Sha512(content).ToLowerInvariant() : Sha512(content);

        Assert.Equal(Query, QueryBlobIntegrity.VerifyAndDecode(content, $"  {sha512} ", Path));
    }

    [Fact]
    public void KnownSha512HexFormatMatchesGetFileHash()
        // Get-FileHash -Algorithm SHA512 / sha512sum hash the raw bytes: "abc" is a well-known test vector.
        => Assert.Equal(
            "DDAF35A193617ABACC417349AE20413112E6FA4E89A97EA20A9EEEE64B55D39A2192992A274FC1A836BA3C23A3FEEBBD454D4423643CE80E2A9AC94FA54CA49F",
            Sha512(Bytes("abc"))
            );

    [Fact]
    public void MismatchThrowsWithoutRevealingActualHash()
    {
        var expected = Sha512(Bytes(Query));
        var tampered = Bytes(Query + " WHERE 1 = 1");

        var ex = Assert.Throws<InvalidDataException>(() => QueryBlobIntegrity.VerifyAndDecode(tampered, expected, Path));

        Assert.Contains("does not match configured Sha512", ex.Message, StringComparison.Ordinal);
        Assert.Contains(Path, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Sha512(tampered), ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LineEndingsChangeTheHash()
    {
        var lf = Bytes("SELECT 1 AS [Id]\nFROM #ChangeSet");
        var crlf = Bytes("SELECT 1 AS [Id]\r\nFROM #ChangeSet");

        _ = Assert.Throws<InvalidDataException>(() => QueryBlobIntegrity.VerifyAndDecode(crlf, Sha512(lf), Path));
    }

    [Theory]
    [InlineData("ABC")]
    [InlineData("")]
    public void WrongLengthHashThrows(string sha512)
    {
        var ex = Assert.Throws<InvalidDataException>(() => QueryBlobIntegrity.VerifyAndDecode(Bytes(Query), sha512, Path));

        Assert.Contains("128 hex characters", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NonHexHashThrows()
    {
        var ex = Assert.Throws<InvalidDataException>(
            () => QueryBlobIntegrity.VerifyAndDecode(Bytes(Query), new string('Z', QueryBlobIntegrity.Sha512HexLength), Path)
            );

        Assert.Contains("not valid hex", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Utf8BomIsHashedButStripped()
    {
        byte[] content = [0xEF, 0xBB, 0xBF, .. Bytes(Query)];

        Assert.Equal(Query, QueryBlobIntegrity.VerifyAndDecode(content, Sha512(content), Path));
        _ = Assert.Throws<InvalidDataException>(() => QueryBlobIntegrity.VerifyAndDecode(content, Sha512(Bytes(Query)), Path));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \r\n\t ")]
    public void BlankBlobThrows(string text)
    {
        var content = Bytes(text);

        var ex = Assert.Throws<InvalidDataException>(() => QueryBlobIntegrity.VerifyAndDecode(content, Sha512(content), Path));

        Assert.Contains("is blank", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidUtf8Throws()
    {
        byte[] content = [0x53, 0xC3, 0x28];

        var ex = Assert.Throws<InvalidDataException>(() => QueryBlobIntegrity.VerifyAndDecode(content, Sha512(content), Path));

        Assert.Contains("not valid UTF-8", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OversizedBlobThrows()
    {
        var content = Enumerable.Repeat((byte)'a', QueryBlobIntegrity.MaxBlobBytes + 1).ToArray();

        var ex = Assert.Throws<InvalidDataException>(() => QueryBlobIntegrity.VerifyAndDecode(content, Sha512(content), Path));

        Assert.Contains("maximum", ex.Message, StringComparison.Ordinal);
    }

    public static TheoryData<string, SyncJobQueryBlob, string> InvalidReferences => new()
    {
        { null, new SyncJobQueryBlob(null, Sha512(Bytes(Query))), "Path is not" },
        { null, new SyncJobQueryBlob(Path, null), "Sha512 is required" },
        { Query, new SyncJobQueryBlob(Path, Sha512(Bytes(Query))), "configure only one" },
        { null, new SyncJobQueryBlob(Path, "1234"), "128 hex characters" }
    };

    [Theory]
    [MemberData(nameof(InvalidReferences))]
    public void InvalidReferenceThrowsValidationException(string inlineQuery, SyncJobQueryBlob blob, string expected)
    {
        var ex = Assert.Throws<SourceQueryValidationException>(
            () => QueryBlobIntegrity.EnsureValidReference(inlineQuery, blob, Scope, "SourceQuery")
            );

        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
        Assert.Contains("SourceQuery", ex.Message, StringComparison.Ordinal);
        Assert.Equal(Scope, ex.TableScope);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Query)]
    public void MissingBlobReferenceIsValid(string inlineQuery)
        => QueryBlobIntegrity.EnsureValidReference(inlineQuery, null, Scope, "SourceQuery");

    [Fact]
    public void CompleteBlobReferenceIsValid()
        => QueryBlobIntegrity.EnsureValidReference(null, new SyncJobQueryBlob(Path, Sha512(Bytes(Query))), Scope, "SourceQuery");
}
