using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using SqlBulkSyncFunction.Models.Job;
using SqlBulkSyncFunction.Models.Schema;

namespace SqlBulkSyncFunction.Helpers;

/// <summary>
/// Validation and SHA-512 integrity verification for opt-in blob-stored queries.
/// </summary>
public static class QueryBlobIntegrity
{
    /// <summary>Maximum accepted blob size in bytes (1 MiB).</summary>
    public const int MaxBlobBytes = 1024 * 1024;

    /// <summary>Length of a SHA-512 hash in hex characters.</summary>
    public const int Sha512HexLength = SHA512.HashSizeInBytes * 2;

    private static ReadOnlySpan<byte> Utf8Bom => [0xEF, 0xBB, 0xBF];

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Whether the table (or any of its triggers) still references a blob query that has not been resolved.
    /// </summary>
    public static bool HasQueryBlobs(this SyncJobTable table)
        => table is not null
            && (
                table.SourceQueryBlob is not null
                || table.SeedSourceQueryBlob is not null
                || table.TargetCandidateQueryBlob is not null
                || table.SourceQueryTriggers?.Any(trigger => trigger?.QueryBlob is not null) == true
            );

    /// <summary>
    /// Ensures a blob reference is complete, has a well-formed hash and is not combined with an inline query.
    /// </summary>
    /// <exception cref="SourceQueryValidationException">The reference is incomplete, malformed or conflicts with <paramref name="inlineQuery"/>.</exception>
    public static void EnsureValidReference(string inlineQuery, SyncJobQueryBlob blob, string scope, string label)
    {
        if (blob is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(blob.Path))
        {
            throw new SourceQueryValidationException(scope, $"{label}: blob Sha512 is configured but Path is not.");
        }

        if (string.IsNullOrWhiteSpace(blob.Sha512))
        {
            throw new SourceQueryValidationException(scope, $"{label}: blob {blob.Path} is configured but Sha512 is not; Sha512 is required.");
        }

        if (inlineQuery is not null)
        {
            throw new SourceQueryValidationException(scope, $"{label}: both an inline query and blob {blob.Path} are configured; configure only one.");
        }

        try
        {
            _ = ParseSha512(blob.Sha512);
        }
        catch (InvalidDataException ex)
        {
            throw new SourceQueryValidationException(scope, $"{label}: blob {blob.Path}: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Normalizes a hex SHA-512 hash for comparison and cache keys (trimmed, upper case).
    /// </summary>
    public static string NormalizeSha512(string sha512) => sha512?.Trim().ToUpperInvariant();

    /// <summary>
    /// Parses a hex SHA-512 hash (case-insensitive).
    /// </summary>
    /// <exception cref="InvalidDataException">Not exactly 128 hex characters.</exception>
    public static byte[] ParseSha512(string sha512)
    {
        var value = sha512?.Trim() ?? string.Empty;

        if (value.Length != Sha512HexLength)
        {
            throw new InvalidDataException($"configured Sha512 must be {Sha512HexLength} hex characters (got {value.Length}).");
        }

        try
        {
            return Convert.FromHexString(value);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException("configured Sha512 is not valid hex.", ex);
        }
    }

    /// <summary>
    /// Verifies the blob's raw bytes against the configured SHA-512 hash and decodes them as UTF-8 (BOM stripped).
    /// </summary>
    /// <exception cref="InvalidDataException">Too large, hash mismatch, invalid UTF-8 or blank content.</exception>
    public static string VerifyAndDecode(ReadOnlySpan<byte> content, string sha512, string path)
    {
        if (content.Length > MaxBlobBytes)
        {
            throw new InvalidDataException($"blob {path} is {content.Length} bytes; the maximum is {MaxBlobBytes} bytes.");
        }

        var expected = ParseSha512(sha512);
        Span<byte> actual = stackalloc byte[SHA512.HashSizeInBytes];
        _ = SHA512.HashData(content, actual);

        if (!CryptographicOperations.FixedTimeEquals(actual, expected))
        {
            throw new InvalidDataException($"blob {path} does not match configured Sha512.");
        }

        var text = content.StartsWith(Utf8Bom) ? content[Utf8Bom.Length..] : content;

        string query;
        try
        {
            query = StrictUtf8.GetString(text);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException($"blob {path} is not valid UTF-8.", ex);
        }

        return string.IsNullOrWhiteSpace(query)
            ? throw new InvalidDataException($"blob {path} is blank.")
            : query;
    }
}
