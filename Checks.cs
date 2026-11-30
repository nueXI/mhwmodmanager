using System.IO.Compression;

namespace Mhw;

internal static class Checks
{
    public static void Run(string root)
    {
        root = Path.GetFullPath(root);
        var game = Path.Combine(root, "game"); Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(game, "MonsterHunterWorld.exe"), "fixture");
        var cache = Path.Combine(root, "ModsCache"); Directory.CreateDirectory(cache);
        string Zip(string name, params (string Path, string Value)[] files)
        {
            var file = Path.Combine(cache, name + ".zip"); using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
            foreach (var f in files) { using var w = new StreamWriter(zip.CreateEntry(f.Path).Open()); w.Write(f.Value); }
            return file;
        }
        const string p = "nativePC/pl/shared.mod3";
        var dest = Path.Combine(game, p);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.WriteAllText(dest, "legacy");
        Zip("First", ("wrapper/" + p, "legacy"), ("wrapper/nativePC/new.tex", "one"));
        Zip("Loader", ("nativePC/pl/shared.mod3", "two"), ("loader.dll", "loader"));
        var data = Path.Combine(root, "data");
        using (var lib = new Library(data))
        {
            lib.SetGame(game); var migration = lib.Prepare(cache, _ => { }); lib.Adopt(migration);
            if (lib.State.Mods.Any(m => m.AddedAt == null || !m.AddedFromCache || m.LastInstalledAt != null))
                throw new Exception("Migrated dates");
            if (DropInput.Kind(cache) != InputKind.Legacy || DropInput.Kind(game) != InputKind.Game ||
                DropInput.Kind(Path.Combine(game, "MonsterHunterWorld.exe")) != InputKind.Game ||
                DropInput.Kind(lib.State.Mods[0].Source) != InputKind.Package) throw new Exception("Drop detection");
            if (lib.FindDuplicate(lib.Inspect(lib.State.Mods[0].Source).Single())?.Id != lib.State.Mods[0].Id)
                throw new Exception("Duplicate package");
            try { lib.Prepare(cache,_=>{},new CancellationToken(true)); throw new Exception("Cancellation ignored"); }
            catch(OperationCanceledException) { }
            if (migration.Mods.Count != 2 || lib.State.Mods[0].Status != "Partial" || File.ReadAllText(dest) != "legacy") throw new Exception("Adoption");
            var next = lib.Copy(); var a = next.Mods[0]; a.Active = a.Files.Select(f => f.Path).ToList(); lib.Apply(next);
            var loader = Path.Combine(game, "loader.dll"); File.WriteAllText(loader, "original");
            next = lib.Copy(); var b = next.Mods[1]; b.Active = b.Files.Select(f => f.Path).ToList(); lib.Apply(next);
            if (File.ReadAllText(dest) != "two" || File.ReadAllText(loader) != "loader") throw new Exception("Deploy");
            var saved = Path.Combine(root, "Test.mhwloadout");
            Loadouts.Save(saved, lib.State);
            if (lib.State.Mods.Any(m => m.LastInstalledAt == null) || DropInput.Kind(saved) != InputKind.Loadout) throw new Exception("Install date or loadout detection");
            next = lib.Copy();
            var package = next.Mods[1];
            var node = FileNode.Build(package, next, true);
            node.Checked = true;
            if (!node.Selected().Select(f => f.Path).SequenceEqual([p])) throw new Exception("Root filter or folder selection");
            Inventory.Select(package, node.Selected().Select(f => f.Path), false, true);
            lib.Apply(next);
            if (File.ReadAllText(dest) != "legacy" || File.ReadAllText(loader) != "loader" || Inventory.Status(package, lib.State.Disk) != "Conflicting")
                throw new Exception("Selective uninstall or conflict status");
            next = lib.Copy();
            next.Mods.Reverse();
            var notes = Loadouts.Restore(saved, next);
            if (notes.Count != 0 || next.Mods[1].Name != "Loader" || next.Mods[1].Active.Count != 2)
                throw new Exception("Loadout restore");
            lib.Apply(next);
            if (File.ReadAllText(dest) != "two") throw new Exception("Selective restore");
            next = lib.Copy(); next.Mods.Reverse(); lib.Apply(next);
            if (File.ReadAllText(dest) != "legacy" || File.ReadAllText(loader) != "loader") throw new Exception("Priority");
            next = lib.Copy(); next.Mods.Reverse(); lib.Apply(next);
            File.WriteAllText(loader, "edited"); next = lib.Copy(); next.Mods[1].Active.Clear(); lib.Apply(next);
            if (File.ReadAllText(dest) != "legacy" || File.ReadAllText(loader) != "original" ||
                !Directory.GetFiles(Path.Combine(data, "Recovered"), "loader.dll", SearchOption.AllDirectories).Any(x => File.ReadAllText(x) == "edited")) throw new Exception("Restore");
            next = lib.Copy(); next.Mods[0].Active.Clear(); lib.Apply(next);
            if (File.Exists(dest) || File.Exists(Path.Combine(game, "nativePC/new.tex"))) throw new Exception("Disable");
            File.WriteAllText(dest, "legacy");
            var unowned = lib.MatchingUnowned(lib.State.Mods[0], [p]);
            if (unowned.Count != 1) throw new Exception("Unmanaged match");
            lib.Apply(lib.Copy(), unowned);
            if (File.Exists(dest)) throw new Exception("Selective removal of legacy file");
            var again = lib.Prepare(cache, _ => { });
            if (again.Mods.Count != 0 || again.Stamps.Count != 0) throw new Exception("Unchanged cache was reimported.");
            var replacement = lib.Inspect(Zip("Replacement", ("nativePC/pl/new.mod3", "update"))).Single();
            next = lib.Copy(); replacement.Id = next.Mods[0].Id; next.Mods[0] = replacement;
            replacement.Active = replacement.Files.Select(f => f.Path).ToList(); lib.Apply(next);
            var changed = Path.Combine(game, "nativePC/pl/new.mod3");
            if (File.ReadAllText(changed) != "update") throw new Exception("Replacement");
            next = lib.Copy(); next.Mods.RemoveAt(0); lib.Apply(next);
            if (File.Exists(changed)) throw new Exception("Removal");
            try { lib.Inspect(Zip("Bad", ("../escape", "x"))); throw new Exception("Bad path accepted"); } catch (InvalidDataException) { }
            var tx = new Transaction(game, "interrupted", [new("loader.dll", Paths.Digest(loader), null)]);
            File.WriteAllText(Path.Combine(data, "pending.json"), System.Text.Json.JsonSerializer.Serialize(tx));
            File.Delete(loader);
        }
        using var restored = new Library(data);
        if (File.ReadAllText(Path.Combine(game, "loader.dll")) != "original") throw new Exception("Crash recovery");
        var window = new MainWindow(restored);
        var duplicate = restored.State.Mods.Single();
        window.HandleInputs([duplicate.Source]).GetAwaiter().GetResult();
        if (restored.State.Mods.Count != 1 || !window.StatusText.Text.Contains("already in library"))
            throw new Exception("Drop pipeline must select an existing archive");
        using (var monitor = new GameChanges(restored.State))
        {
            File.WriteAllText(Path.Combine(game, "loader.dll"), "external edit");
            if (!SpinWait.SpinUntil(() => monitor.IsStale(restored.State), TimeSpan.FromSeconds(4)))
                throw new Exception("External game file detection");
        }
        window.Close();
        WorkflowChecks.Run(Path.Combine(root, "workflow"));
        CrashReportChecks.Run(Path.Combine(root,"crash-reports"));
        LoaderLogChecks.Run(Path.Combine(root, "loader-logs"));
        LibraryToolsChecks.Run(Path.Combine(root, "library-tools"));
        var variantState = restored.Copy();
        var variant = restored.Copy().Mods.Single();
        variant.Id = Guid.NewGuid().ToString("N");
        variantState.Mods.Add(variant);
        restored.Save(variantState);
        try { restored.RecycleStamp(duplicate); throw new Exception("Shared archive allowed for recycling"); }
        catch (IOException) { }
        variantState = restored.Copy();
        variantState.Mods.RemoveAll(m => m.Id == variant.Id);
        restored.Save(variantState);
        var originalStamp = restored.RecycleStamp(duplicate);
        File.AppendAllText(duplicate.Source, "changed after review");
        try { restored.RecycleDisabledMod(duplicate.Id, originalStamp); throw new Exception("Changed archive recycled"); }
        catch (IOException) { }
        if (!File.Exists(duplicate.Source) || restored.State.Mods.Count != 1) throw new Exception("Retry state lost");
        File.WriteAllText(Path.Combine(root, "passed.txt"), "Passed archive import, matching, partial adoption, overlays, priority changes, repeat migration, replacement, removal, loader backup, modified file recovery, disable, unsafe path, restart rollback and WPF construction.");
    }
}
