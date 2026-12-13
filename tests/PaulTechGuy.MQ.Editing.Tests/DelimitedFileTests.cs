// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Editing.Tests;

/// <summary>A delimited text file's bytes as text, and the files turned away.</summary>
public sealed class DelimitedFileTests
{
    static DelimitedFileTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    [Fact]
    public void Utf8_with_a_byte_order_mark_loses_the_mark()
    {
        DelimitedFile.Decode([0xEF, 0xBB, 0xBF, .. "café,1"u8]).Text.ShouldBe("café,1");
    }

    [Fact]
    public void Utf16_in_either_order_is_read_by_its_mark()
    {
        DelimitedFile.Decode([0xFF, 0xFE, .. Encoding.Unicode.GetBytes("a,b")]).Text.ShouldBe("a,b");
        DelimitedFile.Decode([0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("a,b")]).Text.ShouldBe("a,b");
    }

    [Fact]
    public void Valid_utf8_without_a_mark_is_utf8()
    {
        DelimitedFileText read = DelimitedFile.Decode("naïve,2"u8);

        read.Text.ShouldBe("naïve,2");
        read.Note.ShouldBeNull();
    }

    [Fact]
    public void Anything_else_is_windows_1252_and_says_so()
    {
        DelimitedFileText read = DelimitedFile.Decode([.. "caf"u8, 0xE9, .. ",1"u8]);

        read.Text.ShouldBe("café,1");
        read.Note.ShouldBe("Read as Western (Windows-1252)");
    }

    [Fact]
    public void A_workbook_is_refused()
    {
        DelimitedFile.Decode([.. "PK"u8, 3, 4, 20, 0]).Refusal.ShouldBe("This is a workbook, not text; save it as CSV first");
    }

    [Fact]
    public void Nul_bytes_without_a_utf16_mark_are_not_text()
    {
        DelimitedFile.Decode([0x61, 0x00, 0x62, 0x00]).Refusal.ShouldBe("This file is not text");
    }

    [Theory]
    [InlineData("data.CSV", ',')]
    [InlineData("data.tsv", '\t')]
    [InlineData("data.psv", '|')]
    public void The_extension_names_the_separator(string path, char separator)
    {
        DelimitedFile.HintFor(path).ShouldBe(separator);
    }

    [Fact]
    public void A_txt_file_names_no_separator()
    {
        DelimitedFile.HintFor("data.txt").ShouldBeNull();
    }
}
