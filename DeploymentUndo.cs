namespace Mhw;

internal record PriorSelection(string Id, List<string> Active, DateTimeOffset? Installed);
internal record DeploymentUndo(string Label, List<PriorSelection> Selections, Dictionary<string,string?> Originals, List<Change> Files, LoadoutIdentity? PreviousLoadout = null);
internal record UndoReview(string Revision, List<Change> Changes, List<string> External);

internal sealed partial class Library
{
    public UndoReview ReviewUndo()
    {
        var undo = State.Undo ?? throw new IOException("There is no deployment to undo.");
        var changes = new List<Change>();
        var external = new List<string>();
        foreach (var file in undo.Files)
        {
            var path = Paths.Target(State.Game, file.Path);
            var current = File.Exists(path) ? Paths.Digest(path) : null;
            if (current != file.After) external.Add(file.Path);
            changes.Add(new(file.Path, current, file.Before));
        }
        return new(State.Revision, changes, external);
    }

    public void Undo(UndoReview review)
    {
        Recover();
        if (review.Revision != State.Revision || State.Undo is not { } undo) throw new IOException("Review the latest deployment again.");
        if (!File.Exists(Path.Combine(State.Game, "MonsterHunterWorld.exe"))) throw new IOException("Game folder unavailable.");
        if (review.Changes.Count > 0) RequireGameClosed();
        var next = Copy();
        var mods = next.Mods.ToDictionary(m => m.Id);
        var restored = undo.Selections.Select(s =>
        {
            var mod = mods[s.Id];
            mod.Active = s.Active;
            mod.LastInstalledAt = s.Installed;
            return mod;
        }).ToList();
        var remembered = restored.Select(m => m.Id).ToHashSet();
        next.Mods = restored.Concat(next.Mods.Where(m => !remembered.Contains(m.Id))).ToList();
        next.Originals = new(undo.Originals, Paths.CI);
        next.Undo = null;
        next.CurrentLoadout = undo.PreviousLoadout;
        next.Revision = Guid.NewGuid().ToString("N");
        var external = review.External.ToHashSet(Paths.CI);
        foreach (var file in review.Changes)
        {
            var path = Paths.Target(State.Game, file.Path);
            var actual = File.Exists(path) ? Vault.Store(file.Path, output =>
            {
                using var stream = File.OpenRead(path);
                stream.CopyTo(output);
            }).Hash : null;
            if (actual != file.Before) throw new IOException("File changed after review: " + file.Path);
            if (actual != null && external.Contains(file.Path) && actual != file.After)
            {
                var backup = Paths.Target(Path.Combine(Root, "Recovered", next.Revision), file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                File.Copy(Vault.Blob(actual), backup);
            }
        }
        RecordEvent(next,"Undid " + undo.Label,review.Changes.Select(c => c.Path));
        var transaction = new Transaction(State.Game, next.Revision, review.Changes);
        Write(Journal, transaction);
        try
        {
            foreach (var file in review.Changes)
            {
                Put(State.Game, file.Path, file.Before, file.After);
                next.Disk[file.Path] = DiskFile.Read(Paths.Target(State.Game, file.Path), null, file.After);
            }
            Write(Index, next);
            State = next;
        }
        catch { Recover(); throw; }
        File.Delete(Journal);
    }
}
