namespace Mhw;

internal record FileHit(string Path, string? OwnerId, string Owner);

internal sealed partial class Library
{
    // providers and activeOwners are rebuilt on revision changes and shared with the inspector.
    public Dictionary<string,List<FileHit>> FindFiles(string query)
    {
        var hits = new Dictionary<string,List<FileHit>>();
        query = query.Trim().Trim('"').Replace('\\','/');
        var native = query.LastIndexOf("/nativePC/", StringComparison.OrdinalIgnoreCase);
        if (native >= 0) query = query[(native+1)..];
        if (query.Length == 0) return hits;
        EnsureProviders();
        foreach (var path in providers!)
        {
            if (!path.Key.Contains(query,StringComparison.OrdinalIgnoreCase)) continue;
            bool owned = activeOwners!.TryGetValue(path.Key, out var owner);
            var hit = new FileHit(path.Key, owned ? owner.Mod.Id : null, owned ? owner.Mod.Name : "Unmanaged");
            foreach (var mod in path)
            {
                if (!hits.TryGetValue(mod.Id,out var list)) hits.Add(mod.Id,list = []);
                list.Add(hit);
            }
        }
        return hits;
    }
}
