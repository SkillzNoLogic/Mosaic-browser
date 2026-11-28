using System.Runtime.CompilerServices;
using Mosaic.Core.Browser;
using Mosaic.Core.Library;
using Mosaic.Core.Shell;

namespace Mosaic.App.Features.Shell;

/// <summary>
/// The address field's suggestions from the library area: <see cref="BrowserLibrary.SuggestionStream"/>
/// (local results first, then all of history and, when switched on, the search engine's), opened
/// with <see cref="BrowserLibrary.Open"/> (which also switches to an open tab).
/// </summary>
internal static class ShellLibraryBridge
{
    public static void Wire()
    {
        AddressSuggestions.Provider ??= Stream;
        AddressSuggestions.Open ??= (model, suggestion, inNewTab) =>
        {
            if (suggestion.Source is LibrarySuggestion row) model.Library.Open(row, inNewTab);
            else if (inNewTab) model.NewTab(suggestion.Url);
            else model.Navigate(suggestion.Url);
        };
    }

    private static async IAsyncEnumerable<IReadOnlyList<AddressSuggestion>> Stream(
        BrowserModel model, string text, [EnumeratorCancellation] CancellationToken cancel)
    {
        await foreach (var rows in model.Library.SuggestionStream(text, cancel).WithCancellation(cancel))
        {
            yield return [.. rows.Select(row => new AddressSuggestion(row.Title, row.Url ?? row.Value, Kind(row.Kind), row.Detail) { Source = row })];
        }
    }

    private static string Kind(SuggestionKind kind) => kind.ToString().ToLowerInvariant() switch
    {
        var k when k.Contains("tab") => "tab",
        var k when k.Contains("bookmark") => "bookmark",
        var k when k.Contains("history") => "history",
        var k when k.Contains("search") => "search",
        _ => "url",
    };
}
