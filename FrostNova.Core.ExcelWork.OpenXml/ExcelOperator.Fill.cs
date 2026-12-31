using System.Globalization;
using System.Text.RegularExpressions;
using FrostNova.Core.ExcelWork.Internal;
using FrostNova.Core.ExcelWork.Internal.Templates;

namespace FrostNova.Core.ExcelWork
{
    public partial class ExcelOperator
    {
        /// <summary>
        /// Fill the {{tags}} of all sheets with data. {{Name}} is replaced by a value; the rows from {{#Items}} to {{/Items}}
        /// are repeated for each item, and a sheet named "{{#Customers}}{{Name}}" for each customer. Formulas, charts,
        /// tables, merged cells and rules follow.
        /// </summary>
        /// <param name="data">An object, dictionary, DataRow, DataSet or JSON document whose members the tags name.</param>
        /// <param name="culture">For values within texts and for the formats of .NET; by default the current culture.</param>
        /// <exception cref="TemplateException">The template or the data has mistakes. The workbook may be filled in part.</exception>
        public void Fill(object data, CultureInfo? culture = null)
        {
            ArgumentNullException.ThrowIfNull(data);
            culture ??= CultureInfo.CurrentCulture;
            var root = new Scope(DataReader.Plain(data), null);

            var plans = new List<(SheetContext sheet, Scope scope, string? name)>();
            var sheets = Book.Sheets.ToList();
            var removed = new List<SheetContext>();
            for (int i = 0; i < sheets.Count; i++)
            {
                var (mark, name) = NameOf(sheets[i]);
                if (mark == null) { plans.Add((sheets[i], root, name)); continue; }

                // Neighboring sheets for the same list belong together.
                var group = new List<(SheetContext sheet, string? name)> { (sheets[i], name) };
                while (i + 1 < sheets.Count && NameOf(sheets[i + 1]) is ({ } next, var other) && Same(mark, next)) group.Add((sheets[++i], other));
                List<Scope> scopes;
                try
                {
                    scopes = Tag.Expand(mark, new Scopes(root));
                }
                catch (Exception e) when (e is FormatException or UnknownNameException)
                {
                    throw new TemplateException([$"{group[0].sheet.Name}: {e.Message}"]);
                }
                if (scopes.Count == 0) { removed.AddRange(group.Select(g => g.sheet)); continue; }

                int position = Book.PositionOf(group[^1].sheet) + 1;
                var sets = new List<List<SheetContext>> { group.Select(g => g.sheet).ToList() };
                for (int n = 1; n < scopes.Count; n++)
                {
                    var names = new List<string>();
                    foreach (var _ in group) names.Add(GenerateNewSheetName("template", names));
                    var copies = Book.CopySheets(sets[0], names);
                    foreach (var copy in copies) Book.MoveSheet(copy, position++);
                    sets.Add(copies);
                }
                for (int n = 0; n < scopes.Count; n++) for (int k = 0; k < group.Count; k++) plans.Add((sets[n][k], scopes[n], group[k].name));
            }

            // Names first: values may refer to them, and a mistake shows before anything is filled.
            var taken = Book.Sheets.Except(plans.Where(p => p.name != null).Select(p => p.sheet)).Except(removed).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var final = new List<(SheetContext sheet, string name)>();
            foreach (var (sheet, scope, name) in plans)
            {
                if (name == null) continue;
                try
                {
                    final.Add((sheet, Unique(Tag.Render(Tag.Parse(name), new Scopes(scope), culture), taken)));
                }
                catch (Exception e) when (e is FormatException or UnknownNameException)
                {
                    throw new TemplateException([$"{sheet.Name}: {e.Message}"]);
                }
            }
            foreach (var sheet in removed) Book.RemoveSheet(sheet);
            // By way of other names, as a new name may still belong to another sheet of the template.
            foreach (var (sheet, name) in final) if (sheet.Name != name && Book.Find(name) is { } holder && holder != sheet) Book.RenameSheet(holder, GenerateNewSheetName("template"));
            foreach (var (sheet, name) in final) Book.RenameSheet(sheet, name);

            foreach (var (sheet, scope, _) in plans) new TemplateFiller(sheet, scope, culture).Fill();
        }

        private static bool Same(Tag a, Tag b)
            => a.Expression!.Text.Equals(b.Expression!.Text, StringComparison.OrdinalIgnoreCase) && a.Options.Count == b.Options.Count && a.Options.All(o => b.Options.TryGetValue(o.Key, out var other) && other == o.Value);

        /// <summary>The list a sheet is repeated for, and the name with tags, if there are any.</summary>
        private static (Tag? mark, string? name) NameOf(SheetContext sheet)
        {
            if (!Tag.AreIn(sheet.Name)) return (null, null);
            try
            {
                var tags = Tag.Parse(sheet.Name);
                var mark = tags[0].Kind == Tag.TagKind.Open && (tags[0].End < 0 || tags[0].End == tags.Count - 1) ? tags[0] : null;
                if (mark == null) return (null, sheet.Name);
                var name = Regex.Replace(sheet.Name, @"^\{\{.*?\}\}|\{\{/[^}]*\}\}$", "");
                return (mark, name.Length > 0 ? name : mark.Expression!.Text);
            }
            catch (FormatException e)
            {
                throw new TemplateException([$"{sheet.Name}: {e.Message}"]);
            }
        }

        /// <summary>A valid sheet name nobody has: characters Excel does not allow become "_".</summary>
        private static string Unique(string text, HashSet<string> taken)
        {
            var name = Regex.Replace(text.ReplaceLineEndings(" "), @"[\\/?*\[\]:]", "_").Trim().Trim('\'');
            if (name.Length == 0) name = "sheet";
            name = name[..Math.Min(31, name.Length)];
            var result = name;
            for (int n = 2; !taken.Add(result); n++)
            {
                var number = $" ({n})";
                result = name[..Math.Min(name.Length, 31 - number.Length)] + number;
            }
            return result;
        }
    }

    public partial class Sheet
    {
        /// <summary>Fill the {{tags}} of this sheet with data; see <see cref="ExcelOperator.Fill"/>. The name of the sheet stays.</summary>
        public void Fill(object data, CultureInfo? culture = null)
        {
            ArgumentNullException.ThrowIfNull(data);
            new TemplateFiller(_sheet, new Scope(DataReader.Plain(data), null), culture ?? CultureInfo.CurrentCulture).Fill();
        }
    }
}
