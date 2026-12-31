using System.Collections.Concurrent;
using System.Text;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>A font as chosen for a text: the face, and what has to be imitated because the face lacks it.</summary>
    internal sealed record FontChoice(FontFace Face, bool FakeBold, bool FakeItalic);

    /// <summary>Finds the font files of the system.</summary>
    internal sealed class FontCatalog
    {
        private static readonly ConcurrentDictionary<string, Lazy<List<FontFace>>> Directories = new();

        private readonly Dictionary<string, List<FontFace>> _families = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(string, bool, bool), FontChoice> _chosen = new();
        private readonly Dictionary<(FontChoice, int), FontChoice?> _substitutes = new();
        private readonly List<FontFace> _all = new();

        /// <summary>Names a font is known by elsewhere, and similar fonts to use when it is missing.</summary>
        private static readonly string[][] Similar =
        [
            ["Yu Gothic", "游ゴシック", "YuGothic", "Yu Gothic Medium", "Yu Gothic Regular"],
            ["Yu Mincho", "游明朝", "YuMincho"],
            ["MS PGothic", "ＭＳ Ｐゴシック", "MS UI Gothic", "IPAPGothic", "IPAexGothic"],
            ["MS Gothic", "ＭＳ ゴシック", "IPAGothic"],
            ["MS PMincho", "ＭＳ Ｐ明朝", "IPAPMincho", "IPAexMincho"],
            ["MS Mincho", "ＭＳ 明朝", "IPAMincho"],
            ["Meiryo", "メイリオ"], ["Meiryo UI"], ["Yu Gothic UI"],
            ["Calibri", "Carlito"], ["Cambria", "Caladea"], ["Arial", "Liberation Sans", "Arimo", "Helvetica"],
            ["Times New Roman", "Liberation Serif", "Tinos", "Times"], ["Courier New", "Liberation Mono", "Cousine", "Courier"],
        ];

        private static readonly string[] Gothic = ["Yu Gothic", "MS PGothic", "Meiryo", "BIZ UDPGothic", "Hiragino Sans", "Hiragino Kaku Gothic ProN", "Noto Sans CJK JP", "Noto Sans JP", "IPAexGothic", "IPAPGothic", "TakaoPGothic", "VL PGothic"];
        private static readonly string[] Mincho = ["Yu Mincho", "MS PMincho", "BIZ UDPMincho", "Hiragino Mincho ProN", "Noto Serif CJK JP", "Noto Serif JP", "IPAexMincho", "IPAPMincho", "TakaoPMincho"];
        private static readonly string[] Latin = ["Arial", "Liberation Sans", "DejaVu Sans", "Segoe UI", "Segoe UI Symbol", "Segoe UI Emoji", "Noto Sans"];

        public FontCatalog(IEnumerable<string>? directories)
        {
            foreach (var directory in (directories ?? []).Concat(SystemDirectories()))
            {
                foreach (var face in Directories.GetOrAdd(directory, d => new Lazy<List<FontFace>>(() => Scan(d))).Value)
                {
                    _all.Add(face);
                    foreach (var name in face.Families.Append(face.Family))
                    {
                        if (!_families.TryGetValue(Key(name), out var faces)) _families[Key(name)] = faces = new List<FontFace>();
                        if (!faces.Contains(face)) faces.Add(face);
                    }
                }
            }
            if (_all.Count == 0) throw new InvalidOperationException("No fonts were found. Install one (on Linux for example fonts-noto-cjk) or pass its folder in FontDirectories.");
        }

        private static IEnumerable<string> SystemDirectories()
        {
            if (OperatingSystem.IsWindows())
            {
                yield return Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
                yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts");
                yield break;
            }
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (OperatingSystem.IsMacOS())
            {
                yield return "/System/Library/Fonts";
                yield return "/Library/Fonts";
                yield return Path.Combine(home, "Library", "Fonts");
                yield break;
            }
            yield return "/usr/share/fonts";
            yield return "/usr/local/share/fonts";
            yield return Path.Combine(home, ".fonts");
            yield return Path.Combine(home, ".local", "share", "fonts");
        }

        private static List<FontFace> Scan(string directory)
        {
            if (!Directory.Exists(directory)) return [];
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            var files = Directory.EnumerateFiles(directory, "*", options).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".ttf" or ".ttc" or ".otf" or ".otc").Order(StringComparer.Ordinal).ToList();
            return files.AsParallel().AsOrdered().SelectMany(FontFace.Load).ToList();
        }

        /// <summary>Names differ in width and spaces: "ＭＳ Ｐゴシック", "MS Pゴシック".</summary>
        private static string Key(string name) => name.Normalize(NormalizationForm.FormKC).Replace(" ", "");

        private List<FontFace>? Family(string name) => _families.TryGetValue(Key(name), out var faces) ? faces : null;

        /// <summary>The font for a name, or a similar one when it is not installed.</summary>
        public FontChoice Find(string name, bool bold, bool italic)
        {
            if (_chosen.TryGetValue((name, bold, italic), out var known)) return known;
            var faces = Family(name)
                ?? Similar.Where(g => g.Any(n => string.Equals(Key(n), Key(name), StringComparison.OrdinalIgnoreCase))).SelectMany(g => g).Select(Family).FirstOrDefault(f => f != null)
                ?? (name.Contains("明朝") || name.Contains("Mincho", StringComparison.OrdinalIgnoreCase) ? Mincho : name.Any(c => c > 0x7F) || name.Contains("Goth", StringComparison.OrdinalIgnoreCase) ? Gothic : Latin.Concat(Gothic))
                    .Select(Family).FirstOrDefault(f => f != null)
                ?? _all;
            // A full name such as "Yu Gothic Bold" finds one face only; its family has the others.
            // Relatives such as "Arial Narrow" belong to the family "Arial" too, but only as the last choice.
            var face = faces.OrderBy(f => (f.IsBold != bold ? 4 : 0) + (f.IsItalic != italic ? 2 : 0) + (string.Equals(Key(f.Family), Key(name), StringComparison.OrdinalIgnoreCase) ? 0 : 1) + (bold ? 0 : Math.Abs(f.Weight - 400) / 1000.0)).First();
            return _chosen[(name, bold, italic)] = new FontChoice(face, bold && !face.IsBold, italic && !face.IsItalic);
        }

        /// <summary>Another font for a character the chosen one lacks; the chosen one itself when no font has it.</summary>
        public FontChoice For(FontChoice choice, int character, string[] first)
        {
            if (choice.Face.Glyph(character) != 0 || character < 32) return choice;
            if (_substitutes.TryGetValue((choice, character), out var known)) return known ?? choice;
            FontChoice? found = null;
            foreach (var name in (character >= 0x2E80 ? first : []).Concat(choice.Face.Family.Contains("Mincho") ? Mincho : Gothic).Concat(Latin))
            {
                if (Family(name) == null) continue;
                var candidate = Find(name, choice.Face.IsBold || choice.FakeBold, choice.Face.IsItalic || choice.FakeItalic);
                if (candidate.Face.Glyph(character) != 0) { found = candidate; break; }
            }
            _substitutes[(choice, character)] = found;
            return found ?? choice;
        }
    }
}
