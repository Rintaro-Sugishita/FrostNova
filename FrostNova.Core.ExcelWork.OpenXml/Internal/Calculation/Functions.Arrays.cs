namespace FrostNova.Core.ExcelWork.Internal.Calculation
{
    // Functions of Microsoft 365 that rearrange arrays and take texts apart.
    internal static partial class Functions
    {
        /// <summary>Those that take any number of ranges, so that a span of sheets can stand for one range per sheet.</summary>
        internal static readonly HashSet<string> OverSheets = new()
        {
            "SUM", "SUMSQ", "PRODUCT", "AVERAGE", "AVERAGEA", "COUNT", "COUNTA", "MAX", "MAXA", "MIN", "MINA", "MEDIAN", "STDEV", "STDEVP", "STDEV.S", "STDEV.P", "STDEVA", "STDEVPA",
            "VAR", "VARP", "VAR.S", "VAR.P", "VARA", "VARPA", "SKEW", "SKEW.P", "KURT", "GEOMEAN", "HARMEAN", "DEVSQ", "AVEDEV",
        };

        private static object?[,] Table(int rows, int columns, Func<int, int, object?> item)
        {
            if (rows <= 0 || columns <= 0) throw NoItems;
            if ((long)rows * columns > 5_000_000) throw new UnsupportedFormulaException("The array is too large.");
            var result = new object?[rows, columns];
            for (int r = 0; r < rows; r++) for (int c = 0; c < columns; c++) result[r, c] = item(r, c);
            return result;
        }

        private static int Whole(Invocation c, int i) => (int)Math.Clamp(Math.Truncate(c.Number(i)), -10_000_000, 10_000_000);

        /// <summary>The positions kept by TAKE or DROP. Negative counts are from the end.</summary>
        private static (int start, int count) Part(Invocation c, int i, int size, bool drops)
        {
            if (c.IsOmitted(i)) return (0, size);
            int n = Whole(c, i), many = Math.Min(Math.Abs(n), size);
            if (!drops && n == 0) throw NoItems;
            return drops ? (n > 0 ? many : 0, size - many) : (n > 0 ? 0 : size - many, many);
        }

        private static object Stack(Invocation c, bool isVertical)
        {
            var parts = Enumerable.Range(0, c.Count).Select(c.ArrayExpression).ToList();
            int along = isVertical ? 0 : 1, wide = parts.Max(p => p.GetLength(1 - along));
            var places = parts.SelectMany(p => Enumerable.Range(0, p.GetLength(along)).Select(i => (p, i))).ToList();
            object? Item(int line, int at) => places[line] is var (p, i) && at < p.GetLength(1 - along) ? isVertical ? p[i, at] : p[at, i] : ExcelError.NA;
            return isVertical ? Table(places.Count, wide, Item) : Table(wide, places.Count, (r, k) => Item(k, r));
        }

        private static object Line(Invocation c, bool isColumn)
        {
            var source = c.ArrayExpression(0);
            int ignore = c.IsOmitted(1) ? 0 : Whole(c, 1), rows = source.GetLength(0), columns = source.GetLength(1);
            if (ignore is < 0 or > 3) return ExcelError.Value;
            bool byColumn = !c.IsOmitted(2) && c.Condition(2);
            var items = (byColumn ? Enumerable.Range(0, columns).SelectMany(k => Enumerable.Range(0, rows).Select(r => source[r, k])) : source.Cast<object?>())
                .Where(v => !((ignore & 1) != 0 && v == null || (ignore & 2) != 0 && v is ExcelError)).ToList();
            return isColumn ? Table(items.Count, 1, (r, _) => items[r]) : Table(1, items.Count, (_, k) => items[k]);
        }

        private static object Wrap(Invocation c, bool byRow)
        {
            var source = c.ArrayExpression(0);
            if (source.GetLength(0) > 1 && source.GetLength(1) > 1) return ExcelError.Value;
            var items = source.Cast<object?>().ToList();
            int size = Whole(c, 1);
            if (size < 1) return ExcelError.Num;
            object? pad = c.IsOmitted(2) ? ExcelError.NA : c.Value(2);
            int lines = (items.Count + size - 1) / size;
            object? Item(int line, int i) => line * size + i < items.Count ? items[line * size + i] : pad;
            return byRow ? Table(lines, size, Item) : Table(size, lines, (r, k) => Item(k, r));
        }

        private static object Choose(Invocation c, bool rows)
        {
            var source = c.ArrayExpression(0);
            int size = source.GetLength(rows ? 0 : 1);
            var chosen = Enumerable.Range(1, c.Count - 1).SelectMany(i => c.ArrayExpression(i).Cast<object?>()).Select(v => Math.Truncate(Num(v))).Select(n => n > 0 ? n - 1 : n < 0 ? size + n : -1).ToList();
            return chosen.Any(n => n < 0 || n >= size) ? ExcelError.Value : Lines(source, chosen.Select(n => (int)n).ToList(), rows);
        }

        private static object Expand(Invocation c)
        {
            var source = c.ArrayExpression(0);
            int rows = c.IsOmitted(1) ? source.GetLength(0) : Whole(c, 1), columns = c.IsOmitted(2) ? source.GetLength(1) : Whole(c, 2);
            if (rows < source.GetLength(0) || columns < source.GetLength(1)) return ExcelError.Value;
            object? pad = c.IsOmitted(3) ? ExcelError.NA : c.Value(3);
            return Table(rows, columns, (r, k) => r < source.GetLength(0) && k < source.GetLength(1) ? source[r, k] : pad);
        }

        private static string[] Delimiters(Invocation c, int i) => c.IsOmitted(i) ? [] : c.ArrayExpression(i).Cast<object?>().Select(v => Str(Check(v))).ToArray();

        /// <summary>The next delimiter in a text; of several at the same place, the first one listed counts.</summary>
        private static (int at, int length)? Next(string text, int from, string[] delimiters, StringComparison comparison)
        {
            (int at, int length)? best = null;
            foreach (var d in delimiters)
            {
                if (d.Length == 0) continue;
                int at = text.IndexOf(d, from, comparison);
                if (at >= 0 && (best == null || at < best.Value.at)) best = (at, d.Length);
            }
            return best;
        }

        private static StringComparison MatchMode(Invocation c, int i) => c.IsOmitted(i) ? StringComparison.Ordinal : Whole(c, i) switch { 0 => StringComparison.Ordinal, 1 => StringComparison.OrdinalIgnoreCase, _ => throw Bad(ExcelError.Value) };

        /// <summary>TEXTBEFORE and TEXTAFTER.</summary>
        private static object? Side(Invocation c, bool before)
        {
            var text = Str(Check(c.Value(0)));
            var delimiters = Delimiters(c, 1);
            int instance = c.IsOmitted(2) ? 1 : Whole(c, 2);
            var comparison = MatchMode(c, 3);
            bool matchesEnd = !c.IsOmitted(4) && c.Condition(4);
            if (instance == 0 || text.Length > 0 && Math.Abs(instance) > text.Length) return ExcelError.Value;
            if (delimiters.Length == 0 || delimiters.Any(d => d.Length == 0))
            {
                // An empty delimiter is found at once, at the side the search starts from.
                if (delimiters.Length > 1 || Math.Abs(instance) > 1) throw new UnsupportedFormulaException("Several matches of an empty delimiter are not supported.");
                return before == instance > 0 ? "" : text;
            }
            var found = new List<(int at, int length)>();
            for (int from = 0; from <= text.Length && Next(text, from, delimiters, comparison) is { } next; from = next.at + next.length) found.Add(next);
            if (matchesEnd) { if (instance > 0) found.Add((text.Length, 0)); else found.Insert(0, (0, 0)); }
            int index = instance > 0 ? instance - 1 : found.Count + instance;
            if (index < 0 || index >= found.Count) return c.IsOmitted(5) ? ExcelError.NA : c.Value(5);
            return before ? text[..found[index].at] : text[(found[index].at + found[index].length)..];
        }

        private static object TextSplit(Invocation c)
        {
            var text = Str(Check(c.Value(0)));
            string[] columns = Delimiters(c, 1), rows = Delimiters(c, 2);
            if (columns.Concat(rows).Any(d => d.Length == 0) || columns.Length + rows.Length == 0) return ExcelError.Value;
            bool ignoresEmpty = !c.IsOmitted(3) && c.Condition(3);
            var comparison = MatchMode(c, 4);
            object? pad = c.IsOmitted(5) ? ExcelError.NA : c.Value(5);
            List<string> Split(string s, string[] delimiters)
            {
                var parts = new List<string>();
                int from = 0;
                while (delimiters.Length > 0 && Next(s, from, delimiters, comparison) is { } next)
                {
                    parts.Add(s[from..next.at]);
                    from = next.at + next.length;
                }
                parts.Add(s[from..]);
                return ignoresEmpty ? parts.Where(p => p.Length > 0).ToList() : parts;
            }
            var lines = Split(text, rows).Select(l => Split(l, columns)).ToList();
            if (ignoresEmpty) lines.RemoveAll(l => l.Count == 0);
            if (lines.Count == 0) throw new UnsupportedFormulaException("The text has no parts.");
            return Table(lines.Count, lines.Count == 0 ? 0 : lines.Max(l => l.Count), (r, k) => k < lines[r].Count ? lines[r][k] : pad);
        }

        private static void RegisterArrays()
        {
            const int Many = 255;
            General("VSTACK", 1, Many, c => Stack(c, true));
            General("HSTACK", 1, Many, c => Stack(c, false));
            General("TOCOL", 1, 3, c => Line(c, true));
            General("TOROW", 1, 3, c => Line(c, false));
            General("WRAPROWS", 2, 3, c => Wrap(c, true));
            General("WRAPCOLS", 2, 3, c => Wrap(c, false));
            General("CHOOSEROWS", 2, Many, c => Choose(c, true));
            General("CHOOSECOLS", 2, Many, c => Choose(c, false));
            General("EXPAND", 2, 4, Expand);
            foreach (var name in new[] { "TAKE", "DROP" })
            {
                General(name, 2, 3, c =>
                {
                    var source = c.ArrayExpression(0);
                    if (c.IsOmitted(1) && c.IsOmitted(2)) return ExcelError.Value;
                    var (top, rows) = Part(c, 1, source.GetLength(0), name == "DROP");
                    var (left, columns) = Part(c, 2, source.GetLength(1), name == "DROP");
                    return Table(rows, columns, (r, k) => source[top + r, left + k]);
                });
            }
            // The storage forms of @A1:A9 and A1#.
            General("SINGLE", 1, 1, c => c.Calculator.Scalar(c.Raw(0), c.Scope));
            General("ANCHORARRAY", 1, 1, c => c.Calculator.SpillOf(c.Range(0), c.Scope));
            General("TEXTBEFORE", 2, 6, c => Side(c, true));
            General("TEXTAFTER", 2, 6, c => Side(c, false));
            // Several delimiters are alternatives; several values of the others give one result each.
            Lift("TEXTBEFORE TEXTAFTER", i => i != 1);
            General("TEXTSPLIT", 2, 6, TextSplit);
        }
    }
}
