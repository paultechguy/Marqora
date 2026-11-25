// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Domain.Tests;

public class OutlineSectionsTests
{
    private static readonly HashSet<int> None = [];

    /// <summary>A heading per word, as "2:Scope". A leading > is nested; "2:Scope^1" follows an unlisted H1.</summary>
    private static OutlineHeading[] Outline(params string[] headings) =>
        [.. headings.Select((spec, line) =>
        {
            string[] parts = spec.TrimStart('>').Split(':', '^');

            return new OutlineHeading
            {
                Level = int.Parse(parts[0], CultureInfo.InvariantCulture),
                Text = parts[1],
                Slug = parts[1],
                SourceLine = line * 3,
                IsNested = spec.StartsWith('>'),
                ClosesLevel = parts.Length > 2 ? int.Parse(parts[2], CultureInfo.InvariantCulture) : 0,
            };
        })];

    private static string Shown(
        OutlineHeading[] outline, HashSet<int> collapsed, string? term = null, int maxDepth = 0) =>
        string.Join(' ', OutlineSections.Rows(outline, collapsed, term, maxDepth).Select(r => outline[r.Index].Text));

    [Fact]
    public void Nothing_collapsed_shows_everything() =>
        Shown(Outline("1:A", "2:B", "3:C", "1:D"), None).ShouldBe("A B C D");

    [Fact]
    public void An_empty_outline_has_no_rows()
    {
        OutlineSections.Rows([], None, null, 0).ShouldBeEmpty();
        OutlineSections.Expandable([], 0).ShouldBeEmpty();
        OutlineSections.Match([], []).ShouldBeEmpty();
    }

    [Fact]
    public void Collapsing_hides_everything_to_the_next_heading_at_its_level_or_above()
    {
        OutlineHeading[] outline = Outline("1:A", "2:B", "3:C", "2:D", "1:E");

        Shown(outline, [1]).ShouldBe("A B D E");
        Shown(outline, [0]).ShouldBe("A E");
    }

    [Fact]
    public void A_section_inside_a_collapsed_one_keeps_its_own_state()
    {
        OutlineHeading[] outline = Outline("1:A", "2:B", "3:C", "2:D");

        Shown(outline, [0, 1]).ShouldBe("A");
        Shown(outline, [1]).ShouldBe("A B D");
    }

    [Fact]
    public void Skipped_levels_and_a_low_start_still_nest() =>
        Shown(Outline("3:A", "6:B", "4:C", "1:D", "4:E"), [0, 3]).ShouldBe("A D");

    [Fact]
    public void A_nested_heading_belongs_to_the_section_around_it_and_ends_nothing()
    {
        OutlineHeading[] outline = Outline("2:A", ">1:Quoted", "3:B", "2:C");

        Shown(outline, [0]).ShouldBe("A C");
        OutlineSections.Rows(outline, None, null, 0)[1].CanExpand.ShouldBeFalse();
    }

    [Fact]
    public void A_heading_the_outline_does_not_list_still_ends_a_section() =>
        Shown(Outline("1:A", "2:B", "2:C^1"), [0]).ShouldBe("A C");

    [Fact]
    public void Only_listed_subsections_can_be_expanded()
    {
        OutlineHeading[] outline = Outline("1:A", "2:B", "3:C");

        OutlineSections.Rows(outline, None, null, 0).Select(r => r.CanExpand).ShouldBe([true, true, false]);
        OutlineSections.Rows(outline, None, null, 2).Select(r => r.CanExpand).ShouldBe([true, false]);
        OutlineSections.Expandable(outline, 2).ShouldBe([0]);
    }

    [Fact]
    public void A_collapsed_heading_past_the_depth_limit_hides_nothing()
    {
        // The quoted H1 sits under C, which the limit leaves out.
        OutlineHeading[] outline = Outline("1:A", "3:C", ">1:Quoted");

        Shown(outline, [1], maxDepth: 2).ShouldBe("A Quoted");
        OutlineSections.Rows(outline, None, null, 2)[1].Parent.ShouldBe(0);
    }

    [Fact]
    public void A_filter_ignores_collapse()
    {
        OutlineHeading[] outline = Outline("1:Alpha", "2:Beta", "2:Gamma");

        Shown(outline, [0], "bet").ShouldBe("Beta");
        OutlineSections.Rows(outline, None, "a", 0).ShouldAllBe(r => !r.CanExpand);
    }

    [Fact]
    public void Rows_know_their_depth_and_their_place_among_siblings() =>
        OutlineSections.Rows(Outline("1:A", "2:B", "2:C", "1:D"), None, null, 0)
            .Select(r => (r.Depth, r.PositionInSet, r.SizeOfSet))
            .ShouldBe([(0, 1, 2), (1, 1, 2), (1, 2, 2), (0, 2, 2)]);

    // --------------------------------------------------------------- matching

    [Fact]
    public void Lines_moving_changes_nothing()
    {
        OutlineHeading[] before = Outline("1:A", "2:Notes", "1:B", "2:Notes");
        OutlineHeading[] after = [.. before.Select(h => h with { SourceLine = h.SourceLine + 7 })];

        OutlineSections.Match(before, after).ShouldBe([0, 1, 2, 3]);
    }

    [Fact]
    public void An_inserted_heading_is_new_and_the_rest_are_themselves() =>
        OutlineSections.Match(Outline("1:A", "1:B"), Outline("1:A", "2:New", "1:B")).ShouldBe([0, -1, 1]);

    [Fact]
    public void A_deleted_heading_takes_its_state_with_it()
    {
        int[] matches = OutlineSections.Match(Outline("1:A", "1:B", "1:C"), Outline("1:A", "1:C"));

        matches.ShouldBe([0, 2]);
        OutlineSections.Carry(new HashSet<int> { 1, 2 }, matches).ShouldBe([1]);
    }

    [Theory]
    [InlineData("1:A", "1:Renamed", "1:C")]
    [InlineData("1:Renamed", "1:B", "1:C")]
    [InlineData("1:A", "1:B", "1:Renamed")]
    [InlineData("1:A", "2:B", "1:C")]
    public void One_heading_changed_in_place_is_still_that_heading(string first, string second, string third) =>
        OutlineSections.Match(Outline("1:A", "1:B", "1:C"), Outline(first, second, third)).ShouldBe([0, 1, 2]);

    [Fact]
    public void Sections_that_trade_places_take_their_namesake_subsections_with_them() =>
        OutlineSections.Match(
            Outline("1:A", "2:Notes", "1:B", "2:Notes"),
            Outline("1:B", "2:Notes", "1:A", "2:Notes")).ShouldBe([2, 3, 0, 1]);

    [Fact]
    public void Renaming_a_parent_keeps_its_children() =>
        OutlineSections.Match(
            Outline("1:A", "2:One", "2:Two"), Outline("1:Z", "2:One", "2:Two")).ShouldBe([0, 1, 2]);

    [Fact]
    public void Equal_headings_under_one_parent_pair_in_order() =>
        OutlineSections.Match(Outline("2:X", "2:X"), Outline("2:X", "2:X", "2:X")).ShouldBe([0, 1, -1]);

    [Fact]
    public void Every_heading_is_matched_at_most_once()
    {
        OutlineHeading[] before = Outline("1:A", "2:X", "2:X", "1:B", "2:X", "3:Y");
        OutlineHeading[] after = Outline("1:B", "2:X", "1:A", "2:X", "3:Y", "2:X", "2:X", "1:Q");

        int[] real = [.. OutlineSections.Match(before, after).Where(m => m >= 0)];

        real.Distinct().Count().ShouldBe(real.Length);
    }
}
