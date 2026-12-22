// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Domain.Tests;

/// <summary>The remembered order of a Folio's documents, against a set that may have changed since.</summary>
public sealed class FolioArrangementTests
{
    [Fact]
    public void The_arranged_order_comes_back() =>
        FolioArrangement.Apply(["c", "a", "b"], ["a", "b", "c"]).ShouldBe(["c", "a", "b"]);

    [Fact]
    public void Documents_it_has_not_seen_go_last_in_the_order_of_the_tabs() =>
        FolioArrangement.Apply(["c", "a"], ["new2", "a", "new1", "c"]).ShouldBe(["c", "a", "new2", "new1"]);

    [Fact]
    public void A_closed_document_leaves_no_gap() =>
        FolioArrangement.Apply(["c", "closed", "a"], ["a", "c"]).ShouldBe(["c", "a"]);

    [Fact]
    public void A_path_is_the_same_file_whatever_its_case() =>
        FolioArrangement.Apply([@"C:\B.md", @"C:\A.md"], [@"c:\a.md", @"c:\b.md"]).ShouldBe([@"c:\b.md", @"c:\a.md"]);

    [Fact]
    public void With_no_arrangement_the_documents_stay_as_they_are() =>
        FolioArrangement.Apply([], ["b", "a"]).ShouldBe(["b", "a"]);

    [Fact]
    public void A_closed_document_keeps_its_place_when_the_others_are_dragged()
    {
        IReadOnlyList<string> arranged = FolioArrangement.Rearrange(["a", "closed", "b", "c"], ["c", "a", "b"]);

        arranged.ShouldBe(["c", "a", "closed", "b"]);
        FolioArrangement.Apply(arranged, ["a", "b", "c", "closed"]).ShouldBe(["c", "a", "closed", "b"]);
    }

    [Fact]
    public void Closed_documents_at_the_front_stay_there_in_order() =>
        FolioArrangement.Rearrange(["x", "y", "a", "b"], ["b", "a"]).ShouldBe(["x", "y", "b", "a"]);

    [Fact]
    public void Arranging_a_different_set_replaces_the_old_arrangement() =>
        FolioArrangement.Rearrange(["a", "b"], ["y", "x"]).ShouldBe(["y", "x"]);

    [Fact]
    public void An_arrangement_does_not_grow_without_end()
    {
        string[] old = ["open", .. Enumerable.Range(0, FolioArrangement.Limit).Select(i => $"closed{i}")];

        FolioArrangement.Rearrange(old, ["new", "open"]).ShouldBe(["new", "open"]);
    }

    [Fact]
    public void An_arrangement_of_other_documents_does_not_cover_these()
    {
        FolioArrangement.Covers(["a"], ["b"]).ShouldBeFalse();
        FolioArrangement.Covers(["a"], ["b", "A"]).ShouldBeTrue();
    }
}
