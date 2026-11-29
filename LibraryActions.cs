namespace Mhw;

internal sealed partial class Library
{
    public static List<string> ParseTags(string text) => text.Split(',',StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(Paths.CI).Order(Paths.CI).ToList();

    public void Organize(IEnumerable<string> ids, IEnumerable<string> add, IEnumerable<string> remove, bool? favorite, string? family = null)
    {
        var selected = ids.ToHashSet();
        var next = Copy();
        foreach (var mod in next.Mods.Where(m => selected.Contains(m.Id)))
        {
            mod.Tags = mod.Tags.Union(add, Paths.CI).Except(remove,Paths.CI).Order(Paths.CI).ToList();
            if (family != null) mod.Family = family;
            if (favorite.HasValue) mod.Favorite = favorite.Value;
        }
        Save(next);
    }

    public LibraryState Batch(IEnumerable<string> ids, bool install, bool ignoreRoot)
    {
        var next = Copy();
        var selected = ids.ToHashSet();
        var mods = next.Mods.Where(m => selected.Contains(m.Id)).ToArray();
        if (install && mods.Where(m => m.Family.Length > 0).GroupBy(m => m.Family,Paths.CI).Any(g => g.Count() > 1))
            throw new IOException("Select one variant from each group to enable.");
        foreach (var mod in mods)
        {
            if (install) SelectVariant(next,mod,ignoreRoot);
            else Inventory.Select(mod,mod.Files.Select(f => f.Path),false,ignoreRoot);
        }
        return next;
    }

    public LibraryState ChooseWinner(string viewedId, string providerId, string? path, bool ignoreRoot)
    {
        var next = Copy();
        var viewed = next.Mods.Single(m => m.Id == viewedId);
        var chosen = next.Mods.Single(m => m.Id == providerId);
        var competing = viewed.Files.Where(f => (path == null || Paths.CI.Equals(f.Path,path)) && Shared(f.Path))
            .Select(f => f.Path).ToHashSet(Paths.CI);
        competing.IntersectWith(Inventory.EligiblePaths(chosen,ignoreRoot));
        if (competing.Count == 0) throw new IOException("There are no eligible shared files for this choice.");
        Inventory.Select(chosen,competing,true,ignoreRoot);
        DeactivateAlternatives(next,chosen);
        var last = next.Mods.FindLast(m => m.Id != providerId && m.Active.Any(competing.Contains));
        if (last != null && next.Mods.IndexOf(chosen) < next.Mods.IndexOf(last))
        {
            next.Mods.Remove(chosen);
            next.Mods.Insert(next.Mods.IndexOf(last)+1,chosen);
        }
        return next;
    }

    public List<Impact> ReviewSelections(LibraryState next)
    {
        var changes = Preview(next);
        var winners = Winners(next.Mods);
        var old = State.Mods.ToDictionary(m => m.Id);
        foreach (var mod in next.Mods)
        {
            var prev = old[mod.Id].Active.ToHashSet(Paths.CI);
            var active = mod.Active.ToHashSet(Paths.CI);
            foreach (var path in prev.Except(active,Paths.CI).Concat(active.Except(prev,Paths.CI)))
            {
                var owner = winners.TryGetValue(path,out var win) ? win.Mod.Name : "No active provider";
                var group = active.Contains(path) ? "Select" : "Deselect";
                changes.Add(new(path,$"{group} · {mod.Name} · final provider: {owner}"));
            }
        }
        return changes;
    }
}
