namespace HomeKeeper;

internal sealed record CatalogSearchResult(CatalogFolder Folder, string RelativePath);

internal static class CatalogSearch
{
    public static IReadOnlyList<CatalogSearchResult> Find(string root, CatalogFolder catalog, string query)
    {
        var matches = new List<CatalogSearchResult>();
        var pending = new Stack<CatalogFolder>(catalog.Children);
        while (pending.TryPop(out var folder))
        {
            if (folder.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                folder.Card?.Description.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
            {
                matches.Add(new CatalogSearchResult(folder, Path.GetRelativePath(root, folder.Path)));
            }

            foreach (var child in folder.Children)
                pending.Push(child);
        }

        return matches.OrderBy(result => result.RelativePath, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
}
