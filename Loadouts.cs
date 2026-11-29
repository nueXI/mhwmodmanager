using System.Formats.Nrbf;
using System.Text.Json;

namespace Mhw;

internal record LoadoutMod(string Id, string Archive, string Group, string[] Active);
internal record Loadout(int Version, LoadoutMod[] Mods);
internal record PinnedLoadout(string Name, Loadout Snapshot);
internal record LoadoutIdentity(string Name, string Signature);
internal record LegacyMod(string Name, DateTime Created, string Category, List<(string Path, bool Match)> Files);
internal static class Loadouts
{
    public static Loadout Snapshot(LibraryState state) => new(1, state.Mods.Select(m =>
        new LoadoutMod(m.Id, Path.GetFileName(m.Source), m.Group, [.. m.Active])).ToArray());
    public static string Signature(LibraryState state)
    {
        var order = state.Mods.Select(m => new { m.Id, Paths = m.Active.Order(Paths.CI) });
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(order)));
    }
    public static void Save(string path, LibraryState state)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Create(temp))
            {
                JsonSerializer.Serialize(stream, Snapshot(state));
                stream.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
    public static List<LegacyMod> Legacy(string path)
    {
        using var input = File.OpenRead(path);
        var root = NrbfDecoder.DecodeClassRecord(input);
        var list = root.GetClassRecord("modInfos") ?? throw new InvalidDataException("Missing legacy mod list.");
        var count = list.GetInt32("_size");
        static IEnumerable<ClassRecord> Records(ClassRecord record, string member)
        {
            if (record.GetArrayRecord(member) is not SZArrayRecord<SerializationRecord> array)
                throw new InvalidDataException("Unsupported legacy array: " + member);
            return array.GetArray(allowNulls: true).OfType<ClassRecord>();
        }
        return Records(list, "_items").Take(count).Select(m =>
        {
            var files = Records(m, "archiveFiles").Where(f => !f.GetBoolean("isDir")).Select(f => (
                Path: (f.GetString("path") ?? "").Replace('\\', '/').TrimStart('/'),
                Match: f.GetBoolean("installed") && f.GetUInt32("crc") == f.GetUInt32("installedCRC"))).ToList();
            return new LegacyMod(m.GetString("modName")!, m.GetDateTime("date"), m.GetString("category") ?? "", files);
        }).ToList();
    }
    public static List<string> Restore(string path, LibraryState next)
    {
        var notes = new List<string>();
        if (Path.GetExtension(path).Equals(".mlf", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(path).Equals(".db", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var old in Legacy(path))
            {
                var packages = next.Mods.Where(m => Paths.CI.Equals(Path.GetFileName(m.Source), old.Name)).ToList();
                if (packages.Count == 0) { notes.Add("Missing archive: " + old.Name); continue; }
                var mapped = packages.ToDictionary(m => m.Id, m => new Dictionary<string, bool>(Paths.CI));
                var providers = packages.SelectMany(m => m.Files.Select(f => (Mod: m, File: f))).ToLookup(x => x.File.Path, Paths.CI);
                int unmapped = 0;
                foreach (var entry in old.Files)
                {
                    var native = entry.Path.Split('/').ToList().FindIndex(s => Paths.CI.Equals(s, "nativePC"));
                    var rel = native < 0 ? entry.Path : string.Join('/', entry.Path.Split('/').Skip(native));
                    var candidates = providers[rel].Concat(providers["nativePC/" + rel]).Concat(providers[Path.GetFileName(rel)])
                        .Where(x => packages.Count == 1 || entry.Path.StartsWith(x.Mod.Group + "/", StringComparison.OrdinalIgnoreCase))
                        .Where(x => Paths.CI.Equals(x.File.Path, rel) || Paths.CI.Equals(x.File.Path, "nativePC/" + rel) || Paths.CI.Equals(entry.Path, x.Mod.Group + "/" + x.File.Path))
                        .Distinct().ToList();
                    if (candidates.Count != 1) { if (entry.Match) unmapped++; continue; }
                    var match = candidates[0]; mapped[match.Mod.Id][match.File.Path] = entry.Match;
                }
                foreach (var m in packages)
                {
                    var map = mapped[m.Id];
                    if (map.Count == 0) { notes.Add("No mapped files: " + m.Name); continue; }
                    var previous = m.Active.ToHashSet(Paths.CI);
                    m.Active = m.Files.Where(f => map.GetValueOrDefault(f.Path, previous.Contains(f.Path))).Select(f => f.Path).ToList();
                }
                if (unmapped > 0) notes.Add($"{old.Name}: {unmapped} installed entries could not be mapped.");
            }
            return notes;
        }
        var saved = JsonSerializer.Deserialize<Loadout>(File.ReadAllBytes(path));
        return Restore(saved, next);
    }
    public static List<string> Restore(Loadout? saved, LibraryState next)
    {
        var notes = new List<string>();
        if (saved?.Version != 1 || saved.Mods == null) throw new InvalidDataException("Unsupported loadout file.");
        var ordered = new List<Mod>();
        foreach (var item in saved.Mods)
        {
            var mod = next.Mods.Find(m => m.Id == item.Id);
            if (mod == null)
            {
                var matches = next.Mods.Where(m => Paths.CI.Equals(Path.GetFileName(m.Source), item.Archive) && Paths.CI.Equals(m.Group, item.Group)).ToList();
                if (matches.Count == 1) mod = matches[0];
            }
            if (mod == null) { notes.Add("Missing or ambiguous package: " + item.Archive); continue; }
            if (ordered.Contains(mod)) throw new InvalidDataException("Duplicate loadout entry: " + mod.Name);
            var active = item.Active.ToHashSet(Paths.CI);
            mod.Active = mod.Files.Where(f => active.Remove(f.Path)).Select(f => f.Path).ToList();
            if (active.Count > 0) notes.Add($"{mod.Name}: {active.Count} selected files are missing in this version.");
            ordered.Add(mod);
        }
        // Leave packages outside the saved set in their original slots and relative order.
        var included = ordered.Select(m => m.Id).ToHashSet();
        var queue = new Queue<Mod>(ordered);
        next.Mods = next.Mods.Select(m => included.Contains(m.Id) ? queue.Dequeue() : m).ToList();
        return notes;
    }
}
