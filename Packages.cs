using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Mhw;

internal static class Paths
{
    public static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
    public static string FinalPath(string file)
    {
        using var handle = File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var name = new System.Text.StringBuilder(512);
        var size = GetFinalPathNameByHandleW(handle, name, (uint)name.Capacity, 0);
        if (size >= name.Capacity)
        {
            name.EnsureCapacity(checked((int)size + 1));
            size = GetFinalPathNameByHandleW(handle, name, (uint)name.Capacity, 0);
        }
        if (size == 0 || size >= name.Capacity) throw new IOException("Cannot verify the game location: " + file);
        return name.ToString();
    }
    [DllImport("kernel32", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern uint GetFinalPathNameByHandleW(Microsoft.Win32.SafeHandles.SafeFileHandle handle, System.Text.StringBuilder name, uint size, uint flags);
    public static string Clean(string path)
    {
        path = path.Replace('\\', '/');
        while (path.StartsWith("./")) path = path[2..];
        if (path.StartsWith('/') || path.Split('/').Any(p => p.Length == 0 || p is "." or ".." ||
            p.EndsWith('.') || p.EndsWith(' ') || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            Regex.IsMatch(p, @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[1-9¹²³])(?:\.|$)", RegexOptions.IgnoreCase)))
            throw new InvalidDataException("Invalid Windows path: " + path);
        return path;
    }
    public static string Target(string root, string rel)
    {
        var target = Path.Combine(root, Clean(rel).Replace('/', Path.DirectorySeparatorChar));
        for (var p = target; p != null; p = Path.GetDirectoryName(p))
        {
            if (File.Exists(p) || Directory.Exists(p))
                if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Linked game path: " + p);
        }
        return target;
    }
    public static string Digest(string file)
    {
        using var input = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(input));
    }
}

internal record Payload(string Path, string Hash, long Size);
internal class Mod
{
    public string Family { get; set; } = "";
    public string Notes { get; set; } = "";
    public string? PreviewHash { get; set; }
    public List<string> Tags { get; set; } = [];
    public bool Favorite { get; set; }
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Source { get; set; } = "";
    public string Group { get; set; } = "";
    public long? ArchiveSize { get; set; }
    public DateTime? Created { get; set; }
    public DateTimeOffset? AddedAt { get; set; }
    public bool AddedFromCache { get; set; }
    public DateTimeOffset? LastInstalledAt { get; set; }
    public string Category { get; set; } = "";
    public List<Payload> Files { get; set; } = [];
    public List<string> Active { get; set; } = [];
    public string Status => Active.Count == 0 ? "Off" : Active.Count == Files.Count ? "On" : "Partial";
    public int Count => Files.Count;
}
internal sealed class Vault(string root)
{
    public string Blob(string hash)
    {
        if (hash.Length != 64 || !hash.All(char.IsAsciiHexDigit)) throw new InvalidDataException("Invalid content hash");
        return Path.Combine(root, "objects", hash[..2], hash);
    }
    public Payload Store(string name, Action<Stream> copy, ISet<string>? created = null)
    {
        var temp = Path.Combine(root, "staging", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
        try
        {
            using var digest = SHA256.Create();
            long len;
            using (var file = File.Create(temp))
            using (var output = new CryptoStream(file, digest, CryptoStreamMode.Write))
            {
                copy(output);
                output.FlushFinalBlock();
                len = file.Length;
            }
            var hash = Convert.ToHexString(digest.Hash!);
            var dest = Blob(hash);
            if (!File.Exists(dest))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Move(temp, dest);
                created?.Add(hash);
            }
            return new(name, hash, len);
        }
        finally { File.Delete(temp); }
    }
}
internal static class Packages
{
    public static bool Supported(string p) => new[] { ".zip", ".rar", ".7z" }.Contains(Path.GetExtension(p), Paths.CI);
    static readonly HashSet<string> NativeFolders = new("accessory common em ev fsm gui hm npc nue pl plugins quest shell sound stage vfx wp".Split(), Paths.CI);
    static readonly HashSet<string> LoaderFiles = new("dinput8.dll hid.dll loader.dll loader-config.json dtdata.dll dtconfig.json winmm.dll version.dll dxgi.dll".Split(), Paths.CI);
    static bool Ignored(string path) => path.Split('/').Any(p => p.StartsWith('.') || p.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase))
        || new[] { ".txt", ".md", ".url", ".lnk", ".exe", ".bat", ".cmd", ".ps1" }.Contains(Path.GetExtension(path), Paths.CI) && !path.Contains("nativePC/", StringComparison.OrdinalIgnoreCase);
    public static List<Mod> Read(string source, Vault vault, CancellationToken cancel = default, ISet<string>? created = null)
    {
        var files = new List<Payload>();
        void Add(string raw, Action<Stream> copy)
        {
            cancel.ThrowIfCancellationRequested();
            var path = Paths.Clean(raw);
            if (!Ignored(path)) files.Add(vault.Store(path, copy, created));
        }
        if (Directory.Exists(source))
        {
            var prefix = Path.GetFileName(Path.TrimEndingDirectorySeparator(source));
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var file in Directory.EnumerateFiles(source, "*", opts))
                Add(prefix + "/" + Path.GetRelativePath(source, file), o => { using var s = File.OpenRead(file); s.CopyTo(o); });
        }
        else if (Supported(source))
        {
            try { Archive.Read(source, Add); }
            catch (InvalidDataException) when (Path.GetExtension(source).Equals(".rar", StringComparison.OrdinalIgnoreCase) && SevenZip.Find() is not null)
            {
                files.Clear();
                SevenZip.Read(SevenZip.Find()!, source, Add);
            }
        }
        else throw new InvalidDataException("Choose a ZIP, RAR, 7z or folder.");
        foreach (var nested in files.Where(f => Supported(f.Path) && !f.Path.Split('/').Contains("nativePC", Paths.CI)).ToList())
        {
            var prefix = nested.Path[..^Path.GetExtension(nested.Path).Length] + "/";
            Archive.Read(vault.Blob(nested.Hash), (name, copy) => Add(prefix + Paths.Clean(name), copy));
        }
        var mods = new Dictionary<string, Mod>(Paths.CI);
        var destinations = new Dictionary<(string Group, string Target), string>();
        var hasNative = files.Any(f => f.Path.Split('/').Contains("nativePC", Paths.CI));
        var loaderDirs = files.Where(f => !f.Path.Split('/').Contains("nativePC", Paths.CI) && LoaderFiles.Contains(Path.GetFileName(f.Path))).Select(f => Prefix(f.Path)).Distinct(Paths.CI).OrderByDescending(x => x.Length).ToArray();
        foreach (var f in files)
        {
            var parts = f.Path.Split('/');
            var i = Array.FindIndex(parts, p => Paths.CI.Equals(p, "nativePC"));
            string group, dest;
            if (i >= 0 && i < parts.Length - 1)
            {
                group = string.Join('/', parts.Take(i));
                dest = "nativePC/" + string.Join('/', parts.Skip(i + 1));
            }
            else
            {
                var loader = loaderDirs.FirstOrDefault(d => f.Path.StartsWith(d, StringComparison.OrdinalIgnoreCase));
                if (loader != null && Paths.CI.Equals(Prefix(f.Path), loader) &&
                    (LoaderFiles.Contains(parts[^1]) || new[] { ".dll", ".asi", ".json", ".ini", ".cfg", ".toml" }.Contains(Path.GetExtension(parts[^1]), Paths.CI)))
                {
                    group = loader.TrimEnd('/'); dest = parts[^1];
                }
                else if (!hasNative && (i = Array.FindIndex(parts, p => NativeFolders.Contains(p))) >= 0 && i < parts.Length - 1)
                {
                    group = string.Join('/', parts.Take(i)); dest = "nativePC/" + string.Join('/', parts.Skip(i));
                }
                else continue;
            }
            if (!mods.TryGetValue(group, out var m))
            {
                string name = Directory.Exists(source) ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source);
                mods[group] = m = new() { Source = source, Name = name, Group = group };
            }
            var key = (m.Id, dest.ToUpperInvariant());
            if (destinations.TryAdd(key, f.Hash)) m.Files.Add(f with { Path = dest });
            else if (destinations[key] != f.Hash) throw new InvalidDataException("Two archive entries target " + dest);
        }
        if (mods.Count == 0) throw new InvalidDataException("No nativePC tree, recognized asset folder, or supported root loader found.");
        if (mods.Count > 1) foreach (var m in mods.Values) m.Name += " · " + (m.Group == "" ? "Base" : m.Group);
        foreach (var mod in mods.Values) Inventory.Metadata(mod);
        return mods.Values.ToList();
    }
    static string Prefix(string path) => path[..(path.LastIndexOf('/') + 1)];
}

// Read entries as streams. The Windows archive library never receives an extraction destination.
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class Archive
{
    const string Lib = "archiveint.dll";
    [DllImport(Lib)] static extern nint archive_read_new();
    [DllImport(Lib)] static extern int archive_read_support_filter_all(nint a);
    [DllImport(Lib)] static extern int archive_read_support_format_all(nint a);
    [DllImport(Lib, CharSet = CharSet.Unicode, ExactSpelling = true)] static extern int archive_read_open_filename_w(nint a, string path, nuint size);
    [DllImport(Lib)] static extern int archive_read_next_header(nint a, out nint entry);
    [DllImport(Lib)] static extern nint archive_entry_pathname_w(nint entry);
    [DllImport(Lib)] static extern uint archive_entry_filetype(nint entry);
    [DllImport(Lib)] static extern nint archive_entry_hardlink_w(nint entry);
    [DllImport(Lib)] static extern nint archive_error_string(nint a);
    [DllImport(Lib)] static extern nint archive_read_data(nint a, byte[] buffer, nuint size);
    [DllImport(Lib)] static extern int archive_read_free(nint a);
    public static void Read(string path, Action<string, Action<Stream>> add)
    {
        var a = archive_read_new();
        if (a == 0) throw new IOException("Archive reader unavailable.");
        try
        {
            void Check(long result)
            {
                if (result < 0) throw new InvalidDataException(Marshal.PtrToStringUTF8(archive_error_string(a)) ?? "Archive read failed.");
            }
            archive_read_support_filter_all(a); archive_read_support_format_all(a);
            Check(archive_read_open_filename_w(a, path, 65536));
            var buffer = new byte[131072];
            while (true)
            {
                var result = archive_read_next_header(a, out var entry);
                if (result == 1) break;
                Check(result);
                if (archive_entry_filetype(entry) != 0x8000 || archive_entry_hardlink_w(entry) != 0) continue;
                var name = Marshal.PtrToStringUni(archive_entry_pathname_w(entry)) ?? throw new InvalidDataException("Unreadable filename");
                add(name, output =>
                {
                    while (true)
                    {
                        var n = (long)archive_read_data(a, buffer, (nuint)buffer.Length);
                        Check(n);
                        if (n == 0) break;
                        output.Write(buffer, 0, (int)n);
                    }
                });
            }
        }
        finally { archive_read_free(a); }
    }
}
