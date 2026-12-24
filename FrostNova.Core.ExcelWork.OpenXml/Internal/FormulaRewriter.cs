using System.Text;
using System.Text.RegularExpressions;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>
    /// Rewrites the cell references inside a formula while copying everything else verbatim.
    /// String literals, structured references, 3-D references and references to other workbooks are left alone.
    /// </summary>
    internal static class FormulaRewriter
    {
        /// <summary>
        /// Decides what becomes of one reference. <paramref name="sheet"/> is null when the formula names no sheet.
        /// Return null to turn the reference into #REF!.
        /// </summary>
        internal delegate (string? sheet, FormulaRef reference)? Visitor(string? sheet, FormulaRef reference);

        private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '.' or '$' or '\\' or '?';

        private static int WordEnd(string f, int i)
        {
            while (i < f.Length && IsWordChar(f[i])) i++;
            return i;
        }

        /// <summary>Index just past a quoted token starting at <paramref name="i"/> (doubled quotes are escapes).</summary>
        private static int QuotedEnd(string f, int i)
        {
            char quote = f[i++];
            while (i < f.Length)
            {
                if (f[i++] != quote) continue;
                if (i < f.Length && f[i] == quote) i++;
                else break;
            }
            return i;
        }

        /// <summary>Index just past a bracketed token (nested brackets, with ' as the escape character).</summary>
        private static int BracketEnd(string f, int i)
        {
            int depth = 0;
            for (; i < f.Length; i++)
            {
                if (f[i] == '\'') i++;
                else if (f[i] == '[') depth++;
                else if (f[i] == ']' && --depth == 0) return i + 1;
            }
            return f.Length;
        }

        /// <summary>Index just past the reference (or name) at <paramref name="i"/>.</summary>
        private static int ReferenceEnd(string f, int i, out FormulaRef? reference)
        {
            reference = null;
            int end = WordEnd(f, i);
            if (end < f.Length && f[end] == ':')
            {
                int second = WordEnd(f, end + 1);
                if (second > end + 1 && !(second < f.Length && f[second] is '(' or '!' or '[')
                    && FormulaRef.TryParse(f.AsSpan(i, second - i), out var range))
                {
                    reference = range;
                    return second;
                }
            }
            if (!(end < f.Length && f[end] is '(' or '[') && FormulaRef.TryParse(f.AsSpan(i, end - i), out var cell))
            {
                reference = cell;
            }
            return end;
        }

        public static string Rewrite(string formula, Visitor visit)
        {
            var sb = new StringBuilder(formula.Length + 8);
            int i = 0;
            while (i < formula.Length)
            {
                char c = formula[i];
                int start = i;
                string? sheet = null;

                if (c == '"')
                {
                    i = QuotedEnd(formula, i);
                    sb.Append(formula, start, i - start);
                    continue;
                }
                if (c == '#')
                {
                    // Error literals such as #REF! must not be read as a sheet name; a lone "#" is the spill operator.
                    var error = Regex.Match(formula[i..], @"^#(REF!|N/A|DIV/0!|NAME\?|NULL!|NUM!|VALUE!|SPILL!|CALC!|GETTING_DATA)", RegexOptions.IgnoreCase);
                    i += error.Success ? error.Length : 1;
                    sb.Append(formula, start, i - start);
                    continue;
                }
                if (c == '[')
                {
                    // Structured reference, or an external workbook prefix such as [1]Sheet1!A1.
                    i = BracketEnd(formula, i);
                    int name = WordEnd(formula, i);
                    if (name < formula.Length && formula[name] == '!') i = ReferenceEnd(formula, name + 1, out _);
                    sb.Append(formula, start, i - start);
                    continue;
                }
                if (c == '\'')
                {
                    i = QuotedEnd(formula, i);
                    if (i >= formula.Length || formula[i] != '!')
                    {
                        sb.Append(formula, start, i - start);
                        continue;
                    }
                    sheet = formula[(start + 1)..(i - 1)].Replace("''", "'");
                    i++;
                    if (sheet.IndexOfAny(['[', ':']) >= 0)
                    {
                        i = ReferenceEnd(formula, i, out _);
                        sb.Append(formula, start, i - start);
                        continue;
                    }
                }
                else if (IsWordChar(c))
                {
                    int end = WordEnd(formula, i);
                    if (end < formula.Length && formula[end] == '!')
                    {
                        sheet = formula[i..end];
                        i = end + 1;
                    }
                    else if (end < formula.Length && formula[end] == ':')
                    {
                        // Sheet1:Sheet3!A1 spans several sheets.
                        int last = WordEnd(formula, end + 1);
                        if (last > end + 1 && last < formula.Length && formula[last] == '!')
                        {
                            i = ReferenceEnd(formula, last + 1, out _);
                            sb.Append(formula, start, i - start);
                            continue;
                        }
                    }
                }
                else
                {
                    sb.Append(c);
                    i++;
                    continue;
                }

                int refStart = i;
                i = ReferenceEnd(formula, i, out var reference);
                if (reference is not { } found)
                {
                    // A function or a defined name: only its sheet qualifier can matter.
                    sb.Append(formula, start, Math.Max(i, refStart) - start);
                    continue;
                }

                var result = visit(sheet, found);
                if (result is not { } r)
                {
                    sb.Append("#REF!");
                }
                else if (r.sheet == sheet && r.reference == found)
                {
                    sb.Append(formula, start, i - start);
                }
                else
                {
                    if (r.sheet != null) sb.Append(QuoteSheet(r.sheet)).Append('!');
                    sb.Append(r.reference);
                }
            }
            return sb.ToString();
        }

        /// <summary>Quote a sheet name when a formula requires it.</summary>
        public static string QuoteSheet(string name)
        {
            bool plain = Regex.IsMatch(name, @"^[\p{L}_][\p{L}\p{N}_.]*$")
                && !FormulaRef.TryParse(name, out _)
                && !Regex.IsMatch(name, @"^(R\d*C?\d*|C\d*|TRUE|FALSE)$", RegexOptions.IgnoreCase);
            return plain ? name : "'" + name.Replace("'", "''") + "'";
        }

        /// <summary>Move the relative references of a formula, as copying a cell does.</summary>
        public static string Translate(string formula, int rows, int columns)
        {
            if (rows == 0 && columns == 0) return formula;
            return Rewrite(formula, (sheet, r) =>
            {
                var a = r.Area;
                bool wholeColumns = r.Kind == FormulaRef.Notation.Columns, wholeRows = r.Kind == FormulaRef.Notation.Rows;
                var moved = new CellArea(
                    r.AbsRow1 || wholeColumns ? a.Row1 : a.Row1 + rows,
                    r.AbsCol1 || wholeRows ? a.Column1 : a.Column1 + columns,
                    r.AbsRow2 || wholeColumns ? a.Row2 : a.Row2 + rows,
                    r.AbsCol2 || wholeRows ? a.Column2 : a.Column2 + columns);
                if (Math.Min(moved.Row1, moved.Row2) < 1 || Math.Max(moved.Row1, moved.Row2) > ExcelOperator.MAX_ROW_COUNT
                    || Math.Min(moved.Column1, moved.Column2) < 1 || Math.Max(moved.Column1, moved.Column2) > ExcelOperator.MAX_COLUMN)
                {
                    return null;
                }
                return (sheet, r with { Area = moved });
            });
        }

        /// <summary>Convert R1C1 cell references (R1C1, R[1]C[-1], RC) to A1 for the given cell.</summary>
        public static string FromR1C1(string formula, int row, int column)
        {
            const string pattern = "\"(?:[^\"]|\"\")*\"|'(?:[^']|'')*'|(?<![\\p{L}\\p{N}_.])R(\\[-?\\d+\\]|\\d+)?C(\\[-?\\d+\\]|\\d+)?(?![\\p{L}\\p{N}_.(\\[])";
            return Regex.Replace(formula, pattern, m =>
            {
                if (m.Value[0] is '"' or '\'') return m.Value;
                static (int index, bool absolute) Part(Group g, int current)
                {
                    if (!g.Success) return (current, false);
                    return g.Value[0] == '[' ? (current + int.Parse(g.Value[1..^1]), false) : (int.Parse(g.Value), true);
                }
                var (r, absRow) = Part(m.Groups[1], row);
                var (c, absCol) = Part(m.Groups[2], column);
                if (r < 1 || c < 1 || r > ExcelOperator.MAX_ROW_COUNT || c > ExcelOperator.MAX_COLUMN) return "#REF!";
                return (absCol ? "$" : "") + ExcelFunctions.GetColumnName(c) + (absRow ? "$" : "") + r;
            }, RegexOptions.IgnoreCase);
        }

        // Functions newer than the file format must be stored with a prefix, or Excel shows #NAME?.
        private static readonly HashSet<string> Prefixed = new(StringComparer.OrdinalIgnoreCase)
        {
            "XLOOKUP", "XMATCH", "UNIQUE", "SORTBY", "SEQUENCE", "RANDARRAY", "IFS", "SWITCH", "TEXTJOIN", "CONCAT",
            "MAXIFS", "MINIFS", "TEXTSPLIT", "TEXTBEFORE", "TEXTAFTER", "VSTACK", "HSTACK", "TAKE", "DROP", "EXPAND",
            "TOCOL", "TOROW", "WRAPROWS", "WRAPCOLS", "CHOOSECOLS", "CHOOSEROWS", "IFNA", "DAYS", "ISOWEEKNUM", "XOR",
            "NUMBERVALUE", "FORMULATEXT", "ISFORMULA", "SHEET", "SHEETS", "UNICHAR", "UNICODE", "STDEV.S", "STDEV.P",
            "VAR.S", "VAR.P", "MODE.SNGL", "PERCENTILE.INC", "PERCENTILE.EXC", "QUARTILE.INC", "QUARTILE.EXC", "RANK.EQ", "RANK.AVG",
        };

        /// <summary>Add the storage prefixes of newer functions, e.g. XLOOKUP becomes _xlfn.XLOOKUP.</summary>
        public static string AddFunctionPrefixes(string formula)
            => Regex.Replace(formula, "\"(?:[^\"]|\"\")*\"|'(?:[^']|'')*'|(?<![\\p{L}\\p{N}_.])([A-Za-z][A-Za-z0-9.]*)(?=\\()", m =>
            {
                if (!m.Groups[1].Success) return m.Value;
                if (m.Value.ToUpperInvariant() is "FILTER" or "SORT") return "_xlfn._xlws." + m.Value;
                return Prefixed.Contains(m.Value) ? "_xlfn." + m.Value : m.Value;
            });
    }
}
