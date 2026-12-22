// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Domain.Tests;

/// <summary>The documents left out of a Folio, against a set that may have changed since.</summary>
public sealed class FolioSelectionTests
{
    [Fact]
    public void A_document_left_out_opens_unticked_and_a_new_one_does_not() =>
        FolioSelection.Unticked(["b", "closed"], ["a", "b", "new"]).ShouldBe(["b"]);

    [Fact]
    public void A_path_is_the_same_file_whatever_its_case() =>
        FolioSelection.Unticked([@"C:\B.md"], [@"c:\a.md", @"c:\b.md"]).ShouldBe([@"c:\b.md"]);

    [Fact]
    public void A_set_that_was_left_out_entirely_opens_ticked() =>
        FolioSelection.Unticked(["a", "b", "c"], ["a", "b"]).ShouldBeEmpty();

    [Fact]
    public void Ticking_a_document_forgets_that_it_was_left_out() =>
        FolioSelection.Remember(["a", "b"], ["a", "b", "c"], ["b"]).ShouldBe(["b"]);

    [Fact]
    public void A_closed_document_stays_left_out() =>
        FolioSelection.Remember(["closed", "a"], ["a", "b"], ["b"]).ShouldBe(["b", "closed"]);

    [Fact]
    public void Past_the_limit_the_closed_documents_go_first()
    {
        string[] closed = [.. Enumerable.Range(0, FolioSelection.Limit).Select(i => $"closed{i}")];

        IReadOnlyList<string> remembered = FolioSelection.Remember(closed, ["a", "b"], ["a"]);

        remembered.Count.ShouldBe(FolioSelection.Limit);
        remembered[0].ShouldBe("a");
    }
}
