// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Domain;

/// <summary>
/// Puts a freshly written temporary file in place of the real one: the last step of every
/// write Marqora makes through a temporary copy - documents, settings, the user dictionary.
///
/// Replace rather than delete-and-move, so the old file survives a failure here and keeps its
/// permissions and creation time. Tried again, briefly, when Windows says the file is in use.
/// A virus scanner or the search indexer opens a file just written to look at it, and while it
/// does, Replace fails with "Unable to remove the file to be replaced": about one write in a
/// hundred, when the same file was written a moment before. The waits total 750 ms, so a file
/// that really cannot be written still fails at once, as far as anyone waiting can tell, with
/// the error it gave.
///
/// One copy on purpose. The settings and dictionary stores each had their own without the
/// retry, and swallowed the failure as a warning, so a save was now and then lost without a word.
/// </summary>
public static class FileSwap
{
    /// <summary>The waits, in milliseconds, before each further try.</summary>
    private static readonly int[] Retries = [50, 100, 200, 400];

    /// <param name="temporary">The new content, written beside <paramref name="target"/>.</param>
    /// <param name="target">The file to replace, or to create when it is not there.</param>
    /// <param name="retrying">Told about each refusal that is about to be tried again, with the wait in milliseconds, for a log line.</param>
    /// <param name="cancellationToken">Cancels a wait between tries.</param>
    public static async Task ReplaceAsync(
        string temporary,
        string target,
        Action<Exception, int>? retrying = null,
        CancellationToken cancellationToken = default)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (File.Exists(target))
                {
                    File.Replace(temporary, target, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(temporary, target);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < Retries.Length)
            {
                retrying?.Invoke(ex, Retries[attempt]);
                await Task.Delay(Retries[attempt], cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
