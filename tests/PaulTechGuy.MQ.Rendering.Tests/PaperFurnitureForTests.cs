// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Rendering.Tests;

/// <summary>
/// What the Document name box in the export and print dialogs starts with, and that the cover
/// carries the name it is given rather than reaching back into the front matter for its own.
/// </summary>
public class PaperFurnitureForTests
{
    [Fact]
    public void The_suggested_name_is_the_front_matter_title_when_there_is_one()
    {
        PaperFurnitureFor.SuggestedTitle("---\ntitle: Quarterly Report\n---\n\nText.\n", "notes.md")
            .ShouldBe("Quarterly Report");
    }

    [Theory]
    [InlineData("notes.md", "notes")]
    [InlineData("release.notes.markdown", "release.notes")]
    [InlineData("Untitled", "Untitled")]
    public void Without_a_front_matter_title_the_suggested_name_is_the_file_name_without_its_extension(string displayName, string expected)
    {
        PaperFurnitureFor.SuggestedTitle("# A heading\n\nText.\n", displayName).ShouldBe(expected);
    }

    [Fact]
    public void An_empty_front_matter_title_falls_back_to_the_file_name()
    {
        PaperFurnitureFor.SuggestedTitle("---\ntitle: \"\"\n---\n\nText.\n", "notes.md").ShouldBe("notes");
    }

    [Fact]
    public void The_cover_carries_the_name_it_is_given_over_the_front_matter_title()
    {
        PaperFurniture furniture = PaperFurnitureFor.Document(
            "---\ntitle: Quarterly Report\nauthor: A Person\n---\n\nText.\n",
            "Board Pack",
            new ExportLayout { IncludeCoverPage = true },
            HeadingNumbering.Off);

        PaperCover cover = furniture.Cover.ShouldNotBeNull();

        cover.Title.ShouldBe("Board Pack");
        cover.Author.ShouldBe("A Person");
    }
}
