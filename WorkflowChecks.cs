using System.IO.Compression;

namespace Mhw;

internal static class WorkflowChecks
{
    public static void Run(string root)
    {
        var game = Directory.CreateDirectory(Path.Combine(root, "game")).FullName;
        File.WriteAllText(Path.Combine(game, "MonsterHunterWorld.exe"), "");
        var cache = Directory.CreateDirectory(Path.Combine(root,"ModsCache")).FullName;
        var downloads = Directory.CreateDirectory(Path.Combine(root,"downloads")).FullName;
        var data = Path.Combine(root, "data");
        const string shared = "nativePC/pl/shared.tex";
        const string extra = "nativePC/pl/extra.tex";
        void Make(string path, string contents)
        {
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var name in new[] {shared, extra})
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(contents + name);
            }
        }
        var original = Path.Combine(downloads, "sample.zip");
        var occupied = Path.Combine(cache, "sample.zip");
        Make(occupied, "base");
        Make(original, "new");
        var digest = Paths.Digest(original);
        string id;
        using (var lib = new Library(data))
        {
            lib.SetGame(game);
            lib.Adopt(lib.Prepare(cache,_=>{}));
            var candidate = lib.Inspect(original).Single();
            var target = lib.Placement(original);
            if (target == occupied) throw new Exception("Collision not detected");
            var stamp = Library.Stamp(original);
            File.WriteAllText(target,"occupied after review");
            try { lib.PlaceAndAdopt(candidate,target,stamp,true); throw new Exception("Overwrote cache collision"); }
            catch(IOException) { }
            if (!File.Exists(original) || File.ReadAllText(target)!="occupied after review") throw new Exception("Failed placement lost input");
            var final = lib.Placement(original);
            lib.PlaceAndAdopt(candidate, final, stamp, true);
            id = candidate.Id;
            if (File.Exists(original) || Paths.Digest(final)!=digest || lib.State.Mods.Last().Source!=final) throw new Exception("Cache move");
            var oldPath = Path.Combine(downloads, "older.zip");
            Make(oldPath, "older");
            var older = lib.Inspect(oldPath).Single();
            lib.Adopt(new([older], [], new(Paths.CI)));
            var moved = lib.Placement(oldPath);
            lib.PlaceAndAdopt(older, moved, Library.Stamp(oldPath), true, alreadyIndexed: true);
            if (File.Exists(oldPath) || lib.State.Mods.Count != 3 ||
                lib.State.Mods.Single(m => m.Id == older.Id).Source != moved) throw new Exception("Existing archive relocation");
            var withoutOlder = lib.Copy();
            withoutOlder.Mods.RemoveAll(m => m.Id == older.Id);
            lib.Save(withoutOlder);
            var next = lib.Copy();
            foreach(var mod in next.Mods) mod.Active = [shared];
            lib.Apply(next, undoLabel:"Install shared");
            var shown = lib.State.Mods[0];
            var rootNode = FileNode.Build(shown,lib.State,false);
            if (!rootNode.Leaves().Any(n=>n.DiskState=="Different") || !rootNode.Leaves().Any(n=>n.DiskState=="Not installed"))
                throw new Exception("File status colors");
            if (lib.Overlaps(shown,shown.Files).Single().Id != id || !lib.PriorityPreview(shown,shown.Files.First(f=>f.Path==shared)).Contains(shown.Name))
                throw new Exception("Overlap navigation or priority preview");
            next = lib.Copy(); next.Mods.Reverse();
            if (!lib.Preview(next).Any(c=>c.Path==shared && c.Group.Contains(shown.Name))) throw new Exception("Priority review");
            lib.Apply(next,undoLabel:"Raise priority");
            lib.Compact();
        }
        using (var lib = new Library(data))
        {
            var file = Paths.Target(game,shared);
            File.WriteAllText(file,"outside edit");
            var review = lib.ReviewUndo();
            if(!review.External.Contains(shared)) throw new Exception("External edit missed");
            File.WriteAllText(file,"newer edit");
            try { lib.Undo(review); throw new Exception("Stale undo accepted"); } catch (IOException) { }
            lib.Undo(lib.ReviewUndo());
            if (lib.State.Undo!=null || lib.State.Mods.Last().Id!=id || File.ReadAllText(file)!="new"+shared ||
                !Directory.EnumerateFiles(Path.Combine(data,"Recovered"),"shared.tex",SearchOption.AllDirectories).Any(f=>File.ReadAllText(f)=="newer edit"))
                throw new Exception("Undo after restart");
            var matches = lib.FindFiles(Path.Combine(game,shared).Replace('/','\\'));
            if (matches.Count != 2 || matches.Values.Any(v => v.Single().OwnerId != id)) throw new Exception("Path search and active provider");
            var ids = lib.State.Mods.Select(m=>m.Id).ToArray();
            lib.Organize(ids,Library.ParseTags("Weapon, weapon, VFX"),[],true);
            lib.Organize([id],[],["weapon"],null);
            if (lib.State.Mods.Any(m=>!m.Favorite || !m.Tags.Contains("VFX")) || lib.State.Mods.Last().Tags.Count!=1) throw new Exception("Batch tags");
            var pin = new PinnedLoadout("Everyday",Loadouts.Snapshot(lib.State));
            var pinned = lib.Copy();
            pinned.Pins.Add(pin);
            pinned.CurrentLoadout=new(pin.Name,Loadouts.Signature(pinned));
            lib.Save(pinned);
            var batch=lib.Batch(ids,true,false);
            if (!lib.ReviewSelections(batch).Any(x=>x.Path==extra)) throw new Exception("Batch preview");
            lib.Apply(batch,undoLabel:"Both");
            if (Loadouts.Signature(lib.State)==lib.State.CurrentLoadout!.Signature) throw new Exception("Modified loadout");
            var winner = lib.ChooseWinner(id,ids[0],shared,false);
            if (!lib.ReviewSelections(winner).Any(c=>c.Path==extra)) throw new Exception("Collateral winner preview");
            lib.Apply(winner,undoLabel:"Choose winner");
            if (File.ReadAllText(file)!="base"+shared) throw new Exception("Winner deployment");
            lib.Undo(lib.ReviewUndo());
            if (File.ReadAllText(file)!="new"+shared) throw new Exception("Winner undo");
            var switched=lib.Copy();
            Loadouts.Restore(switched.Pins.Single().Snapshot,switched);
            lib.Apply(switched,undoLabel:"Switch loadout");
            if (File.Exists(Paths.Target(game,extra)) || Loadouts.Signature(lib.State)!=lib.State.CurrentLoadout!.Signature) throw new Exception("Pinned loadout switch");
            using var watch = new CacheWatcher(cache);
            var indexed = lib.State.Mods.Select(m=>m.Source).ToHashSet(Paths.CI);
            var fresh = Path.Combine(cache, "new arrival.zip");
            using (var locked=File.Open(fresh,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                Thread.Sleep(1600);
                if (watch.Poll(indexed).Contains(fresh)) throw new Exception("Offered a locked archive");
            }
            if (!SpinWait.SpinUntil(()=>watch.Poll(indexed).Contains(fresh),TimeSpan.FromSeconds(6))) throw new Exception("Cache arrival missed");
            watch.Dismiss([fresh]);
            if (watch.Poll(indexed).Contains(fresh)) throw new Exception("Arrival kept prompting");
        }
    }
}
