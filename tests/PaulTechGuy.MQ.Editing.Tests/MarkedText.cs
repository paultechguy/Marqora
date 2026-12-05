// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.Editing.Tests;

/// <summary>
/// A document written with its caret or selection marked in place: ¦ is the caret, « and » the
/// two ends of a selection. Shared by the color command's tests and the format painter's.
/// </summary>
internal static class MarkedText
{
    /// <summary>The document with its marks taken out, and the caret or selection they marked.</summary>
    public static EditContext Marked(string marked)
    {
        int caret = marked.IndexOf('¦', StringComparison.Ordinal);
        int start;
        int end;
        string document;

        if (caret >= 0)
        {
            document = marked.Remove(caret, 1);
            start = end = caret;
        }
        else
        {
            start = marked.IndexOf('«', StringComparison.Ordinal);
            end = marked.IndexOf('»', StringComparison.Ordinal) - 1;
            document = marked.Remove(start, 1).Remove(end, 1);
        }

        string[] lines = document.Split('\n');

        return new EditContext(lines, 0, new TextRange(Position(document, start), Position(document, end)));
    }

    private static TextPosition Position(string document, int offset)
    {
        int line = 0;
        int lineStart = 0;

        for (int i = 0; i < offset; i++)
        {
            if (document[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }

        return new TextPosition(line, offset - lineStart);
    }
}
