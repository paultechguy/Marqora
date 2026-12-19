// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging.Abstractions;
using PaulTechGuy.MQ.Abstractions.Services;
using PaulTechGuy.MQ.Domain;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Services.Tests;

/// <summary>
/// No document active while documents are open, which is what File > Start Screen asks for. The
/// documents have to come through it untouched, and any one of them has to be able to end it.
/// </summary>
public sealed class DeactivateTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly FakeFileWatcherFactory _watchers = new();
    private readonly DocumentWorkspace _workspace;

    public DeactivateTests() =>
        _workspace = new DocumentWorkspace(
            _watchers,
            new FakeSettingsService(),
            new FakeDocumentLocks(),
            new FakeDocumentPins(),
            FakeBookmarks.Create(),
            new FakeRecycleBin(),
            NullLogger<DocumentWorkspace>.Instance);

    public void Dispose()
    {
        _workspace.Dispose();
        _folder.Dispose();
    }

    private async Task<MarkdownDocument> OpenAsync(string name = "notes.md", string text = "# Notes\n")
    {
        string path = _folder.Write(name, text);

        return await _workspace.OpenAsync(path, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Deactivating_keeps_every_document_and_its_unsaved_text()
    {
        MarkdownDocument first = await OpenAsync("a.md");
        MarkdownDocument second = await OpenAsync("b.md");
        _workspace.ApplyEdit(second.Id, "# Changed\n");

        _workspace.Deactivate();

        _workspace.Active.ShouldBeNull();
        _workspace.Documents.Select(d => d.Id).ShouldBe([first.Id, second.Id]);
        _workspace.Find(second.Id)!.Text.ShouldBe("# Changed\n");
        _workspace.Find(second.Id)!.IsDirty.ShouldBeTrue();
    }

    [Fact]
    public async Task Deactivating_is_announced_once()
    {
        MarkdownDocument document = await OpenAsync();
        List<WorkspaceChangedEventArgs> changes = [];
        _workspace.Changed += (_, e) => changes.Add(e);

        _workspace.Deactivate();
        _workspace.Deactivate();

        WorkspaceChangedEventArgs change = changes.ShouldHaveSingleItem();
        change.Change.ShouldBe(WorkspaceChange.Deactivated);
        change.DocumentId.ShouldBe(document.Id);
    }

    [Fact]
    public void Deactivating_an_empty_workspace_says_nothing()
    {
        bool raised = false;
        _workspace.Changed += (_, _) => raised = true;

        _workspace.Deactivate();

        raised.ShouldBeFalse();
    }

    [Fact]
    public async Task The_document_just_left_can_be_activated_again()
    {
        MarkdownDocument document = await OpenAsync();
        _workspace.Deactivate();

        _workspace.Activate(document.Id);

        _workspace.Active?.Id.ShouldBe(document.Id);
    }

    [Fact]
    public async Task Opening_a_file_that_is_already_open_brings_it_back()
    {
        MarkdownDocument document = await OpenAsync();
        _workspace.Deactivate();

        await _workspace.OpenAsync(document.Path!, TestContext.Current.CancellationToken);

        _workspace.Active?.Id.ShouldBe(document.Id);
    }

    [Fact]
    public async Task Closing_a_document_while_none_is_active_activates_nothing()
    {
        await OpenAsync("a.md");
        MarkdownDocument second = await OpenAsync("b.md");
        _workspace.Deactivate();

        _workspace.Close(second.Id);

        _workspace.Active.ShouldBeNull();
        _workspace.Documents.Count.ShouldBe(1);
    }
}
