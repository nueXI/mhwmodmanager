using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Mhw;

internal sealed partial class Library
{
    public string CacheFolder
    {
        get
        {
            if (State.CacheFolder is { Length: > 0 } saved) return saved;
            // Older indexes already point into the legacy manager's ModsCache.
            foreach (var mod in State.Mods.Where(m => m.AddedFromCache))
                for (var dir = Directory.GetParent(mod.Source); dir != null; dir = dir.Parent)
                    if (Paths.CI.Equals(dir.Name, "ModsCache")) return dir.FullName;
            return Path.Combine(Root, "ModsCache");
        }
    }

    public string Placement(string source)
    {
        var cache = Path.TrimEndingDirectorySeparator(CacheFolder);
        if (source.StartsWith(cache + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return source;
        var target = Path.Combine(cache, Path.GetFileName(source));
        for (int i = 2; File.Exists(target) || Directory.Exists(target); i++)
            target = Path.Combine(cache, $"{Path.GetFileNameWithoutExtension(source)} ({i}){Path.GetExtension(source)}");
        return target;
    }

    public static string Stamp(string path)
    {
        var info = new FileInfo(path);
        return info.Length + "-" + info.LastWriteTimeUtc.Ticks;
    }

    // Publish the complete archive before recording it. A crash before index commit
    // leaves a discoverable cache file; the original is released only after commit.
    public void PlaceAndAdopt(Mod mod, string target, string stamp, bool singleVariant, bool alreadyIndexed = false)
    {
        var source = mod.Source;
        void Record()
        {
            if (alreadyIndexed)
            {
                var next = Copy();
                next.CacheFolder ??= CacheFolder;
                foreach (var entry in next.Mods.Where(m => Paths.CI.Equals(m.Source, source)))
                    entry.Source = target;
                next.Imports.Remove(source);
                if (singleVariant) next.Imports[target] = Stamp(target);
                Save(next);
                return;
            }
            mod.Source = target;
            mod.Category = Path.GetFileName(Path.GetDirectoryName(target)) ?? "";
            var stamps = new Dictionary<string, string>(Paths.CI);
            if (singleVariant) stamps[target] = Stamp(target);
            Adopt(new([mod], [], stamps), Paths.CI.Equals(source, target) ? null : source);
        }
        PlaceArchive(source,target,stamp,Record);
    }

    public void PlaceArchive(string source,string target,string stamp,Action record)
    {
        if (Paths.CI.Equals(source, target))
        {
            using var guard = File.OpenRead(source);
            if (Stamp(source) != stamp) throw new IOException("Archive changed. Import it again.");
            record();
            return;
        }
        Directory.CreateDirectory(CacheFolder);
        // Hold the same source handle through copy and deletion, including across volumes.
        using var handle = CreateFileW(source, 0x80010000, FileShare.Read, 0, FileMode.Open, 0, 0);
        if (handle.IsInvalid) throw new IOException("Cannot move the source archive: " + new Win32Exception().Message);
        using var input = new FileStream(handle, FileAccess.Read);
        if (Stamp(source) != stamp) throw new IOException("Archive changed. Import it again.");
        var staging = Path.Combine(CacheFolder, ".import-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output);
                output.Flush(true);
            }
            File.SetLastWriteTimeUtc(staging, File.GetLastWriteTimeUtc(source));
            File.Move(staging, target); // Never overwrite a collision that appeared after review.
            using var published = File.OpenRead(target);
            record();
            int delete = 1;
            if (!SetFileInformationByHandle(handle, 4, ref delete, sizeof(int)))
                throw new IOException("Added to the cache. Windows kept the original archive at " + source);
        }
        finally { File.Delete(staging); }
    }

    [DllImport("kernel32", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, nint security, FileMode disposition, uint flags, nint template);
    [DllImport("kernel32", SetLastError=true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref int info, int size);
}
