using System.Text.RegularExpressions;

namespace DanyaVPN;

internal static class GeoAssets
{
    public static string Resolve(string coreDirectory)
    {
        var pointer = Path.Combine(coreDirectory, "geo-active.txt");
        if (File.Exists(pointer))
        {
            using var stream = new FileStream(pointer, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var generation = reader.ReadToEnd().Trim();
            if (Regex.IsMatch(generation, @"\Av[0-9a-f]{32}\z", RegexOptions.CultureInvariant))
            {
                var directory = Path.Combine(coreDirectory, "geo-sets", generation);
                if (Complete(directory)) return directory;
            }
        }

        if (Complete(coreDirectory)) return coreDirectory;
        throw new FileNotFoundException("Не найден комплект geoip.dat и geosite.dat.");
    }

    public static string FileDate(string coreDirectory)
    {
        try {
            var dir = Resolve(coreDirectory);
            var ip = File.GetLastWriteTime(Path.Combine(dir,"geoip.dat"));
            var site = File.GetLastWriteTime(Path.Combine(dir,"geosite.dat"));
            if(ip.Year<2000 || site.Year<2000) return "Нет даты";
            return "Файлы · " + (ip>site?ip:site).ToString("dd.MM.yyyy");
        }
        catch (IOException) { return "Нет файлов"; }
        catch (UnauthorizedAccessException) { return "Нет доступа"; }
    }

    public static string ActiveSource(string coreDirectory)
    {
        if (BuildConfig.IsPersonal) return "server";
        try
        {
            var dir = Resolve(coreDirectory);
            var meta = Path.Combine(dir, "geo-source.txt");
            if (File.Exists(meta))
            {
                var tag = File.ReadAllText(meta).Trim().ToLowerInvariant();
                if (tag.Length > 0) return tag;
            }
        }
        catch { }
        return "bundled";
    }

    public static bool IsRunetfreedomActive(string coreDirectory) =>
        !BuildConfig.IsPersonal && string.Equals(ActiveSource(coreDirectory), "runetfreedom", StringComparison.OrdinalIgnoreCase);

    public static string PublishPair(string coreDirectory, byte[] geoip, byte[] geosite, string sourceTag)
    {
        Directory.CreateDirectory(coreDirectory);
        var generation = "v" + Guid.NewGuid().ToString("N");
        var setsRoot = Path.Combine(coreDirectory, "geo-sets");
        var directory = Path.Combine(setsRoot, generation);
        Directory.CreateDirectory(directory);

        var pointer = Path.Combine(coreDirectory, "geo-active.txt");
        var pending = Path.Combine(coreDirectory, $"geo-active.{generation}.pending");
        try
        {
            File.WriteAllBytes(Path.Combine(directory, "geoip.dat"), geoip);
            File.WriteAllBytes(Path.Combine(directory, "geosite.dat"), geosite);
            File.WriteAllText(Path.Combine(directory, "geo-source.txt"), sourceTag.Trim().ToLowerInvariant());
            File.WriteAllText(pending, generation);
            File.Move(pending, pointer, true);
        }
        finally
        {
            try { if (File.Exists(pending)) File.Delete(pending); } catch { }
        }

        PruneOldSets(setsRoot, directory, 2);
        return directory;
    }

    static void PruneOldSets(string setsRoot, string activeDir, int keep)
    {
        try
        {
            if (!Directory.Exists(setsRoot)) return;
            var activeFull = Path.GetFullPath(activeDir);
            var dirs = Directory.EnumerateDirectories(setsRoot)
                .Select(d => new DirectoryInfo(d))
                .Where(d => Regex.IsMatch(d.Name, @"\Av[0-9a-f]{32}\z", RegexOptions.CultureInvariant))
                .OrderByDescending(d => d.LastWriteTimeUtc)
                .ToList();
            var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { activeFull };
            foreach (var d in dirs)
            {
                if (kept.Count >= keep) break;
                kept.Add(Path.GetFullPath(d.FullName));
            }
            foreach (var d in dirs)
            {
                if (!kept.Contains(Path.GetFullPath(d.FullName)))
                    try { d.Delete(true); } catch { }
            }
        }
        catch { }
    }

    static bool Complete(string directory) =>
        File.Exists(Path.Combine(directory, "geoip.dat")) && File.Exists(Path.Combine(directory, "geosite.dat"));
}
