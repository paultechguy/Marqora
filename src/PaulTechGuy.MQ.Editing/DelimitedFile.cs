// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text;

namespace PaulTechGuy.MQ.Editing;

/// <summary>What <see cref="DelimitedFile.Decode"/> made of a file's bytes.</summary>
/// <param name="Text">The text, or null when the file was refused.</param>
/// <param name="Note">How it was read, when that is worth saying; null otherwise.</param>
/// <param name="Refusal">Why it was not read, for the status line; null when it was.</param>
public sealed record DelimitedFileText(string? Text, string? Note, string? Refusal);

/// <summary>
/// Reads a delimited text file for Insert > Table from CSV File: the encoding worked out from the
/// bytes, and the files that are not text turned away before they become a table of noise.
///
/// A byte order mark says UTF-8 or UTF-16 outright. Without one, the text is read as UTF-8 if it is
/// valid UTF-8, and as Windows-1252 otherwise, since that is what a spreadsheet saving "CSV" on
/// Windows writes in most of the world, and it is said so the reader knows to look at the accents.
/// </summary>
public static class DelimitedFile
{
    /// <summary>Files larger than this are refused before they are read.</summary>
    public const long MaxBytes = 20 * 1024 * 1024;

    /// <summary>The file types the Open dialog offers.</summary>
    public static IReadOnlyList<string> Extensions { get; } = [".csv", ".tsv", ".psv", ".txt"];

    /// <summary>The separator a file's extension names, or null for one that names none.</summary>
    public static char? HintFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".csv" => ',',
        ".tsv" => '\t',
        ".psv" => '|',
        _ => null,
    };

    public static DelimitedFileText Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith("PK\u0003\u0004"u8))
        {
            return new DelimitedFileText(null, null, "This is a workbook, not text; save it as CSV first");
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return new DelimitedFileText(new UTF8Encoding(false).GetString(bytes[3..]), null, null);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return new DelimitedFileText(Encoding.Unicode.GetString(bytes[2..]), null, null);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return new DelimitedFileText(Encoding.BigEndianUnicode.GetString(bytes[2..]), null, null);
        }

        if (bytes.Contains((byte)0))
        {
            return new DelimitedFileText(null, null, "This file is not text");
        }

        try
        {
            var strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

            return new DelimitedFileText(strict.GetString(bytes), null, null);
        }
        catch (DecoderFallbackException)
        {
            // Registered once at startup; without it .NET knows no Windows code pages.
            Encoding western = Encoding.GetEncoding(1252);

            return new DelimitedFileText(western.GetString(bytes), "Read as Western (Windows-1252)", null);
        }
    }
}
