// Cleans up old packages in publish_packages\ and .localNuget\.
//
// Per package ID:
//   - stable versions        : keep the newest 2, delete the rest
//   - release candidates     : (any pre-release whose label has no "dev", e.g. 1.6.2-rc.1)
//                              keep the newest 2 that are newer than the newest stable
//                              version; delete those a stable release has superseded
//   - local dev builds       : (label contains "dev") always deleted, as before
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;

// ===== 設定 =====
var targetDirs = new[]
{
    Path.GetFullPath("publish_packages", AppContext.BaseDirectory),
    Path.GetFullPath(".localNuget", AppContext.BaseDirectory)
};

// ===== 実行 =====
foreach (var dir in targetDirs)
{
    CleanupOldPackages(dir, keepCount: 2);
}

Console.WriteLine();
Console.WriteLine("All cleanup completed.");
Console.WriteLine();
Console.WriteLine("Press any key to exit...");
Console.ReadKey(intercept: true);

// =========================
// パッケージ掃除ロジック
// =========================
static void CleanupOldPackages(string directory, int keepCount)
{
    if (!Directory.Exists(directory))
    {
        Console.WriteLine($"[Skip] Directory not found: {directory}");
        return;
    }

    Console.WriteLine($"Target: {directory}");

    var packages = new List<PackageFile>();
    foreach (var file in Directory.EnumerateFiles(directory, "*.nupkg", SearchOption.TopDirectoryOnly)
                                  .Where(f => !f.EndsWith(".snupkg", StringComparison.OrdinalIgnoreCase))
                                  .Select(f => new FileInfo(f)))
    {
        var pkg = PackageFile.TryParse(file);
        if (pkg == null)
        {
            Console.WriteLine($"  Skip (unrecognized name): {file.Name}");
            continue;
        }
        // ① ローカルの dev ビルドは従来どおり即削除
        if (pkg.IsDev)
        {
            Delete(pkg, "dev build");
            continue;
        }
        packages.Add(pkg);
    }

    foreach (var group in packages.GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase))
    {
        // ② 安定版は新しい keepCount 件だけ残す
        var stables = group.Where(p => !p.IsPreRelease).OrderByDescending(p => p, PackageFile.Order).ToList();
        foreach (var old in stables.Skip(keepCount))
            Delete(old, "old");

        // ③ rc は「最新の安定版より新しい」ものを新しい順に keepCount 件だけ残す。
        //    同じ番号以下の安定版が出たもの(= 正式版に置き換わったもの)は削除する。
        var newestStable = stables.FirstOrDefault();
        var candidates = group.Where(p => p.IsPreRelease).OrderByDescending(p => p, PackageFile.Order).ToList();
        var kept = 0;
        foreach (var rc in candidates)
        {
            if (newestStable != null && rc.Numeric <= newestStable.Numeric)
                Delete(rc, $"superseded by {newestStable.VersionText}");
            else if (kept >= keepCount)
                Delete(rc, "old pre-release");
            else
                kept++;
        }
    }

    Console.WriteLine();
}

static void Delete(PackageFile pkg, string reason)
{
    Console.WriteLine($"  Delete ({reason}): {pkg.File.Name}");
    pkg.File.Delete();
}

/// <summary>A .nupkg file name split into ID and NuGet version (x.y.z[.w][-label]).</summary>
record PackageFile(FileInfo File, string Id, Version Numeric, string? Label)
{
    // Lazy ID: the version is the shortest tail that parses as one.
    private static readonly Regex NameRegex = new(
        @"^(?<id>.+?)\.(?<num>\d+\.\d+\.\d+(?:\.\d+)?)(?:-(?<label>[0-9A-Za-z.\-]+))?$",
        RegexOptions.CultureInvariant);

    public bool IsPreRelease => Label != null;
    public bool IsDev => Label != null && Label.Contains("dev", StringComparison.OrdinalIgnoreCase);
    public string VersionText => Label == null ? Numeric.ToString() : $"{Numeric}-{Label}";

    public static PackageFile? TryParse(FileInfo file)
    {
        var m = NameRegex.Match(Path.GetFileNameWithoutExtension(file.Name));
        if (!m.Success || !Version.TryParse(m.Groups["num"].Value, out var numeric))
            return null;
        var label = m.Groups["label"].Success ? m.Groups["label"].Value : null;
        return new PackageFile(file, m.Groups["id"].Value, numeric, label);
    }

    /// <summary>SemVer 2.0 precedence: numeric part, then a release above any pre-release, then the label.</summary>
    public static readonly IComparer<PackageFile> Order = Comparer<PackageFile>.Create((a, b) =>
    {
        var c = a.Numeric.CompareTo(b.Numeric);
        if (c != 0) return c;
        if (a.Label == null || b.Label == null)
            return (a.Label == null ? 1 : 0) - (b.Label == null ? 1 : 0);
        return CompareLabels(a.Label, b.Label);
    });

    // rc.2 < rc.10: numeric identifiers compare as numbers, others ordinally; numbers sort first.
    private static int CompareLabels(string a, string b)
    {
        var xs = a.Split('.');
        var ys = b.Split('.');
        for (var i = 0; i < Math.Min(xs.Length, ys.Length); i++)
        {
            var xNum = long.TryParse(xs[i], out var x);
            var yNum = long.TryParse(ys[i], out var y);
            var c = (xNum, yNum) switch
            {
                (true, true) => x.CompareTo(y),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(xs[i], ys[i]),
            };
            if (c != 0) return c;
        }
        return xs.Length.CompareTo(ys.Length);
    }
}
