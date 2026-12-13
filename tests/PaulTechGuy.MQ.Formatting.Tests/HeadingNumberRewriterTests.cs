// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Formatting.Tests;

public class HeadingNumberRewriterTests
{
    private static string Number(
        string markdown,
        HeadingNumbering start = HeadingNumbering.FromHeading1,
        HeadingNumberStyle style = HeadingNumberStyle.TwoSpaces) =>
        HeadingNumberRewriter.Apply(markdown, start, style).Text;

    private static string Strip(string markdown) => HeadingNumberRewriter.Remove(markdown).Text;

    // -------------------------------------------------------------- numbering

    [Fact]
    public void An_unnumbered_document_is_numbered_from_the_first_heading()
    {
        Number(
            """
            # Introduction
            ## Purpose
            ## Scope
            # Method
            """).ShouldBe(
            """
            # 1  Introduction
            ## 1.1  Purpose
            ## 1.2  Scope
            # 2  Method
            """);
    }

    [Fact]
    public void Numbering_from_heading_two_leaves_the_title_alone()
    {
        Number(
            """
            # Specification
            ## Introduction
            ## Scope
            """,
            HeadingNumbering.FromHeading2).ShouldBe(
            """
            # Specification
            ## 1  Introduction
            ## 2  Scope
            """);
    }

    [Fact]
    public void A_numbered_document_is_renumbered_rather_than_prefixed()
    {
        // The case the command exists for: a section inserted into a numbered document, where
        // every number below it is now one out. Prefixing instead of replacing would give
        // "1  1  Alpha".
        Number(
            """
            # 1  Alpha
            # Inserted
            # 2  Beta
            """).ShouldBe(
            """
            # 1  Alpha
            # 2  Inserted
            # 3  Beta
            """);
    }

    [Fact]
    public void Renumbering_a_document_that_is_already_right_changes_nothing()
    {
        const string document = "# 1  Alpha\n## 1.1  One\n# 2  Beta";

        HeadingNumberRewriter.Result result =
            HeadingNumberRewriter.Apply(document, HeadingNumbering.FromHeading1, HeadingNumberStyle.TwoSpaces);

        result.IsUnchanged.ShouldBeTrue();
        result.Changed.ShouldBe(0);
        result.Text.ShouldBe(document);
    }

    [Fact]
    public void Moving_the_start_level_down_takes_the_title_number_off()
    {
        Number("# 1  Alpha\n## 1.1  One", HeadingNumbering.FromHeading2).ShouldBe("# Alpha\n## 1  One");
    }

    [Theory]
    [InlineData(HeadingNumberStyle.TwoSpaces, "# 1  Alpha")]
    [InlineData(HeadingNumberStyle.OneSpace, "# 1 Alpha")]
    [InlineData(HeadingNumberStyle.DotSpace, "# 1. Alpha")]
    [InlineData(HeadingNumberStyle.ParenSpace, "# 1) Alpha")]
    [InlineData(HeadingNumberStyle.Tab, "# 1\tAlpha")]
    public void Each_style_writes_its_own_separator(HeadingNumberStyle style, string expected)
    {
        Number("# Alpha", HeadingNumbering.FromHeading1, style).ShouldBe(expected);
    }

    [Fact]
    public void Numbering_from_off_is_removing()
    {
        Number("# 1  Alpha\n# 2  Beta", HeadingNumbering.Off).ShouldBe("# Alpha\n# Beta");
    }

    // --------------------------------------------------------------- removing

    [Fact]
    public void Removing_takes_the_numbers_and_leaves_the_words()
    {
        Strip(
            """
            # 1 Introduction
            ## 1.1 Purpose
            # 2 Method
            """).ShouldBe(
            """
            # Introduction
            ## Purpose
            # Method
            """);
    }

    [Fact]
    public void A_document_that_never_had_numbers_is_left_alone()
    {
        const string document = "# 2026 Budget\n## Overview\n## 3D Printing";

        HeadingNumberRewriter.Result result = HeadingNumberRewriter.Remove(document);

        result.IsUnchanged.ShouldBeTrue();
        result.Text.ShouldBe(document);
    }

    [Fact]
    public void A_year_inside_a_numbered_document_keeps_its_number()
    {
        Strip(
            """
            # 1 Introduction
            # 2 Scope
            # 2026 Budget
            # 4 Method
            """).ShouldBe(
            """
            # Introduction
            # Scope
            # 2026 Budget
            # Method
            """);
    }

    [Fact]
    public void Sub_section_numbers_within_a_named_parent_are_removed()
    {
        // The parent's own number is its words, so it stays; the sub-sections lose theirs. The
        // "Background" section puts the phases second and third, so no count explains them.
        Strip(
            """
            ## Background
            ## Phase 1 — Prep
            ### 1.1 Pipeline routing
            ### 1.2 Cut Release workflow
            ## Phase 2 — Cutover
            ### 2.1 Freeze dev
            """).ShouldBe(
            """
            ## Background
            ## Phase 1 — Prep
            ### Pipeline routing
            ### Cut Release workflow
            ## Phase 2 — Cutover
            ### Freeze dev
            """);
    }

    // ------------------------------------------------------------ round trip

    [Fact]
    public void Numbering_an_unnumbered_document_and_removing_gives_the_original_back()
    {
        // The invariant the pair stands on. Anything that breaks it means the two commands
        // disagree about what a number is.
        const string document =
            """
            # Introduction

            Some prose about 2026 and 3D printing.

            ## Purpose
            ### Detail
            ## Scope
            # Method
            """;

        Strip(Number(document)).ShouldBe(document);
    }

    [Theory]
    [InlineData(HeadingNumberStyle.TwoSpaces)]
    [InlineData(HeadingNumberStyle.OneSpace)]
    [InlineData(HeadingNumberStyle.DotSpace)]
    [InlineData(HeadingNumberStyle.ParenSpace)]
    [InlineData(HeadingNumberStyle.Tab)]
    public void The_round_trip_holds_for_every_style(HeadingNumberStyle style)
    {
        const string document = "# Alpha\n## One\n## Two\n# Beta\n### Deep";

        Strip(Number(document, HeadingNumbering.FromHeading1, style)).ShouldBe(document);
    }

    // ----------------------------------------------------------- not touched

    [Fact]
    public void Line_endings_survive_untouched()
    {
        // The result is the input with prefixes spliced in, never a document reassembled from
        // lines, so a file's endings come out as they went in - mixed ones included.
        Number("# Alpha\r\n## One\r\n").ShouldBe("# 1  Alpha\r\n## 1.1  One\r\n");
        Number("# Alpha\r\n## One\n# Beta").ShouldBe("# 1  Alpha\r\n## 1.1  One\n# 2  Beta");
    }

    [Fact]
    public void Fenced_code_and_front_matter_are_not_touched()
    {
        Number(
            """
            ---
            title: Something
            ---

            # Alpha

            ```bash
            # not a heading
            ```

            ## One
            """).ShouldBe(
            """
            ---
            title: Something
            ---

            # 1  Alpha

            ```bash
            # not a heading
            ```

            ## 1.1  One
            """);
    }

    [Fact]
    public void An_empty_heading_counts_but_is_not_given_a_number()
    {
        // It has to keep its place in the count, or everything below it renumbers. Writing into
        // it would turn an empty heading into one titled "2".
        Number("# Alpha\n#\n# Beta").ShouldBe("# 1  Alpha\n#\n# 3  Beta");
    }

    [Fact]
    public void An_underlined_heading_is_numbered_in_place()
    {
        Number("Alpha\n=====\nOne\n---").ShouldBe("1  Alpha\n=====\n1.1  One\n---");
    }

    [Fact]
    public void Trailing_and_leading_whitespace_on_other_lines_is_preserved()
    {
        Number("# Alpha\n\n   indented prose   \n\n## One").ShouldBe(
            "# 1  Alpha\n\n   indented prose   \n\n## 1.1  One");
    }

    [Fact]
    public void An_empty_document_is_left_alone()
    {
        HeadingNumberRewriter.Apply(string.Empty, HeadingNumbering.FromHeading1, HeadingNumberStyle.TwoSpaces)
            .IsUnchanged.ShouldBeTrue();

        HeadingNumberRewriter.Remove(string.Empty).IsUnchanged.ShouldBeTrue();
    }

    // ------------------------------------------------------------------ links

    [Fact]
    public void A_link_to_a_renamed_heading_is_moved()
    {
        // The breakage this exists to stop. Numbering "Scope" makes its anchor "2--scope", and
        // a link left pointing at "#scope" is dead - silently, because it still looks clickable.
        Number(
            """
            # Contents

            - [Scope](#scope)

            # Scope
            """).ShouldBe(
            """
            # 1  Contents

            - [Scope](#2--scope)

            # 2  Scope
            """);
    }

    [Fact]
    public void A_whole_table_of_contents_moves()
    {
        HeadingNumberRewriter.Result result = HeadingNumberRewriter.Apply(
            """
            # Contents

            - [Introduction](#introduction)
            - [Scope](#scope)

            # Introduction
            # Scope
            """,
            HeadingNumbering.FromHeading1,
            HeadingNumberStyle.TwoSpaces);

        result.LinksMoved.ShouldBe(2);
        result.Text.ShouldContain("(#2--introduction)");
        result.Text.ShouldContain("(#3--scope)");
    }

    [Fact]
    public void Removing_the_numbers_moves_the_links_back()
    {
        // The round trip has to hold for the links too, or the pair leaves a document that
        // neither numbers its headings nor resolves its own contents.
        const string document =
            """
            # Contents

            - [Scope](#scope)
            - [Method](#method)

            # Scope
            # Method
            """;

        Strip(Number(document)).ShouldBe(document);
    }

    [Fact]
    public void A_duplicate_heading_keeps_its_link_pointing_at_the_right_one()
    {
        // Two headings reading "Scope" are "scope" and "scope-1"; numbering makes them distinct
        // on their own, so the counted suffix disappears and the link has to follow it.
        Number(
            """
            [second](#scope-1)

            # Scope
            # Scope
            """).ShouldBe(
            """
            [second](#2--scope)

            # 1  Scope
            # 2  Scope
            """);
    }

    [Fact]
    public void A_link_in_a_comment_is_left_as_written()
    {
        HeadingNumberRewriter.Result result = HeadingNumberRewriter.Apply(
            "[Scope](#scope)\n\n<!-- old: [Scope](#scope) -->\n\n# Scope",
            HeadingNumbering.FromHeading1,
            HeadingNumberStyle.TwoSpaces);

        result.LinksMoved.ShouldBe(1);
        result.Text.ShouldBe("[Scope](#1--scope)\n\n<!-- old: [Scope](#scope) -->\n\n# 1  Scope");
    }

    [Fact]
    public void A_reference_definition_and_an_html_anchor_move_too()
    {
        HeadingNumberRewriter.Result result = HeadingNumberRewriter.Apply(
            "[ref]: #scope\n\n<a href=\"#scope\">go</a>\n\n# Scope",
            HeadingNumbering.FromHeading1,
            HeadingNumberStyle.TwoSpaces);

        result.LinksMoved.ShouldBe(2);
        result.Text.ShouldBe("[ref]: #1--scope\n\n<a href=\"#1--scope\">go</a>\n\n# 1  Scope");
    }

    [Fact]
    public void A_link_written_as_an_example_is_left_alone()
    {
        HeadingNumberRewriter.Result result = HeadingNumberRewriter.Apply(
            """
            # Scope

            Write it as `[text](#scope)` in your source.

            ```markdown
            [text](#scope)
            ```
            """,
            HeadingNumbering.FromHeading1,
            HeadingNumberStyle.TwoSpaces);

        result.LinksMoved.ShouldBe(0);
        result.Text.ShouldContain("`[text](#scope)`");
        result.Text.ShouldContain("```markdown\n[text](#scope)\n```");
    }

    [Fact]
    public void A_link_into_another_document_is_left_alone()
    {
        HeadingNumberRewriter.Result result = HeadingNumberRewriter.Apply(
            "[x](other.md#scope)\n\n# Scope",
            HeadingNumbering.FromHeading1,
            HeadingNumberStyle.TwoSpaces);

        result.LinksMoved.ShouldBe(0);
        result.Text.ShouldContain("[x](other.md#scope)");
    }

    [Fact]
    public void A_heading_whose_anchor_cannot_be_read_from_the_source_is_reported_not_guessed()
    {
        // The source says "[Scope](https://example.com)"; the rendered heading says "Scope".
        // Slugifying the source would invent "scopehttpsexamplecom" and repoint a working link
        // at a name nothing has, which is worse than leaving it where the author put it.
        HeadingNumberRewriter.Result result = HeadingNumberRewriter.Apply(
            "[go](#scope)\n\n# [Scope](https://example.com)",
            HeadingNumbering.FromHeading1,
            HeadingNumberStyle.TwoSpaces);

        result.UncertainHeadings.ShouldBe(1);
        result.UncertainLines.ShouldBe([3]);
        result.LinksMoved.ShouldBe(0);
        result.Text.ShouldContain("[go](#scope)");
        result.Text.ShouldContain("# 1  [Scope](https://example.com)");
    }

    [Fact]
    public void An_intraword_underscore_is_not_emphasis_and_does_not_make_a_heading_uncertain()
    {
        HeadingNumberRewriter.Result result = HeadingNumberRewriter.Apply(
            "[go](#snake_case)\n\n# snake_case",
            HeadingNumbering.FromHeading1,
            HeadingNumberStyle.TwoSpaces);

        result.UncertainHeadings.ShouldBe(0);
        result.LinksMoved.ShouldBe(1);
        result.Text.ShouldContain("[go](#1--snake_case)");
    }

    [Fact]
    public void A_link_is_matched_without_case_the_way_the_dead_anchor_check_matches_it()
    {
        HeadingNumberRewriter.Apply("[go](#Scope)\n\n# Scope", HeadingNumbering.FromHeading1, HeadingNumberStyle.TwoSpaces)
            .Text.ShouldContain("[go](#1--scope)");
    }

    [Fact]
    public void A_document_with_no_links_reports_none_moved()
    {
        HeadingNumberRewriter.Apply("# Alpha\n## One", HeadingNumbering.FromHeading1, HeadingNumberStyle.TwoSpaces)
            .LinksMoved.ShouldBe(0);
    }

    [Fact]
    public void A_commented_heading_is_neither_numbered_nor_counted()
    {
        HeadingNumberRewriter.Apply(
                "# 1  A\n\n<!--\n# 2  Old\n-->\n\n# C\n\n# 2  B",
                HeadingNumbering.FromHeading1,
                HeadingNumberStyle.TwoSpaces)
            .Text.ShouldBe("# 1  A\n\n<!--\n# 2  Old\n-->\n\n# 2  C\n\n# 3  B");
    }

    // ------------------------------------------------------------------ count

    [Fact]
    public void The_count_is_the_headings_that_actually_moved()
    {
        HeadingNumberRewriter.Result result = HeadingNumberRewriter.Apply(
            "# 1  Alpha\n# Inserted\n# 2  Beta",
            HeadingNumbering.FromHeading1,
            HeadingNumberStyle.TwoSpaces);

        // Alpha was already "1" and did not move; the other two did.
        result.Changed.ShouldBe(2);
    }

    // ------------------------------------------------------------ counting from zero

    private const string ZeroBased =
        """
        # Plan
        ## 0. Summary
        ## 1. Today
        ### Settled
        ### 1a. Settled later
        ## 2. Risks
        """;

    [Fact]
    public void Removing_numbers_from_a_document_counting_from_zero_takes_them_all()
    {
        Strip(ZeroBased).ShouldBe(
            """
            # Plan
            ## Summary
            ## Today
            ### Settled
            ### 1a. Settled later
            ## Risks
            """);
    }

    [Fact]
    public void A_document_counting_from_zero_is_renumbered_from_zero()
    {
        // A section inserted ahead of "Today" moves everything below it up by one, from zero.
        Number(
            """
            # Plan
            ## 0. Summary
            ## Inserted
            ## 1. Today
            ## 2. Risks
            """,
            HeadingNumbering.FromHeading2,
            HeadingNumberStyle.DotSpace).ShouldBe(
            """
            # Plan
            ## 0. Summary
            ## 1. Inserted
            ## 2. Today
            ## 3. Risks
            """);
    }

    [Fact]
    public void Renumbering_a_count_from_zero_at_another_level_starts_from_one()
    {
        Number(
            """
            # Plan
            ## 0. Summary
            ## 1. Today
            """,
            HeadingNumbering.FromHeading1,
            HeadingNumberStyle.DotSpace).ShouldBe(
            """
            # 1. Plan
            ## 1.1. Summary
            ## 1.2. Today
            """);
    }

    // ------------------------------------------------------------ only the levels already numbered

    private static string Renumber(string markdown, HeadingNumbering start = HeadingNumbering.FromHeading2) =>
        HeadingNumberRewriter.Apply(markdown, start, HeadingNumberStyle.DotSpace, numberedLevelsOnly: true).Text;

    [Fact]
    public void Renumbering_only_numbered_levels_leaves_bare_sub_sections_alone()
    {
        // A section inserted between 1 and 2; the sub-sections were never numbered, and one opens
        // with a letter-suffixed label that is words rather than a number.
        Renumber(
            """
            # Plan
            ## 0. Summary
            ### Settled
            ## Inserted
            ## 1. Today
            ### 1a. Later
            ## 2. Risks
            """).ShouldBe(
            """
            # Plan
            ## 0. Summary
            ### Settled
            ## 1. Inserted
            ## 2. Today
            ### 1a. Later
            ## 3. Risks
            """);
    }

    [Fact]
    public void A_numbered_level_is_renumbered_in_full_including_its_new_headings()
    {
        Renumber(
            """
            ## 1. A
            ### 1.1. One
            ### New
            #### Deep
            ## 2. B
            """).ShouldBe(
            """
            ## 1. A
            ### 1.1. One
            ### 1.2. New
            #### Deep
            ## 2. B
            """);
    }

    [Fact]
    public void Only_numbered_levels_changes_nothing_for_a_document_without_numbers()
    {
        Renumber(
            """
            ## A
            ### One
            """).ShouldBe(
            """
            ## 1. A
            ### 1.1. One
            """);
    }

    [Fact]
    public void Only_numbered_levels_is_ignored_when_the_count_starts_below_them()
    {
        // The document numbers "##", but the count was asked to start at "###": there is no depth
        // of its own at or below the start to keep, so every level from there down is numbered.
        Renumber(
            """
            ## 1. A
            ### One
            ## 2. B
            """,
            HeadingNumbering.FromHeading3).ShouldBe(
            """
            ## A
            ### 1. One
            ## B
            """);
    }

    [Fact]
    public void The_numbered_depth_is_the_deepest_level_carrying_a_real_number()
    {
        HeadingNumberRewriter.Read("# T\n## 1 A\n### 1.1 B\n#### Deep\n## 2 C\n").NumberedDepth.ShouldBe(3);
        HeadingNumberRewriter.Read("# T\n## A\n").NumberedDepth.ShouldBe(0);
    }
}
