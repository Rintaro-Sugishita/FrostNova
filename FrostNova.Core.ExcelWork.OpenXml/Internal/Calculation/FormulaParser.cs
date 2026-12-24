using System.Globalization;
using System.Text;

namespace FrostNova.Core.ExcelWork.Internal.Calculation
{
    /// <summary>Thrown when a result cannot be determined with certainty. The cell is then left to Excel.</summary>
    internal sealed class UnsupportedFormulaException(string message) : Exception(message);

    /// <summary>An Excel error such as #N/A, which is an ordinary value in formulas.</summary>
    internal sealed record ExcelError(string Code)
    {
        public static readonly ExcelError Value = new("#VALUE!"), Div0 = new("#DIV/0!"), Ref = new("#REF!"), NA = new("#N/A"), Num = new("#NUM!"), Name = new("#NAME?");
        public override string ToString() => Code;
    }

    internal abstract record Node;
    internal sealed record ConstantNode(object? Value) : Node;
    internal sealed record ReferenceNode(string? Sheet, CellArea Area) : Node;
    internal sealed record NameNode(string? Sheet, string Name) : Node;
    internal sealed record TableNode(string? Table, string Specifier) : Node;
    internal sealed record CallNode(string Function, IReadOnlyList<Node> Arguments) : Node;
    internal sealed record UnaryNode(char Operator, Node Operand) : Node;
    internal sealed record BinaryNode(string Operator, Node Left, Node Right) : Node;
    internal sealed record ArrayNode(object?[,] Values) : Node;

    /// <summary>Parses the storage form of a formula (English function names, comma separators).</summary>
    internal sealed class FormulaParser
    {
        private readonly string _f;
        private int _i;

        private FormulaParser(string formula) => _f = formula;

        public static Node Parse(string formula)
        {
            var parser = new FormulaParser(formula);
            var node = parser.Comparison();
            parser.Skip();
            return parser._i == formula.Length ? node : throw parser.Unsupported();
        }

        private UnsupportedFormulaException Unsupported() => new($"Cannot interpret the formula at position {_i + 1}: {_f}");

        private void Skip()
        {
            while (_i < _f.Length && char.IsWhiteSpace(_f[_i])) _i++;
        }

        private bool Accept(string token)
        {
            Skip();
            if (string.CompareOrdinal(_f, _i, token, 0, token.Length) != 0) return false;
            _i += token.Length;
            return true;
        }

        private void Expect(string token)
        {
            if (!Accept(token)) throw Unsupported();
        }

        private Node LeftAssociative(Func<Node> operand, params string[] operators)
        {
            var left = operand();
            while (operators.FirstOrDefault(Accept) is { } op) left = new BinaryNode(op, left, operand());
            return left;
        }

        // Lowest to highest precedence. Unlike in most languages, the sign binds tighter than the power.
        private Node Comparison() => LeftAssociative(Concatenation, "<>", "<=", ">=", "=", "<", ">");
        private Node Concatenation() => LeftAssociative(Sum, "&");
        private Node Sum() => LeftAssociative(Product, "+", "-");
        private Node Product() => LeftAssociative(Power, "*", "/");
        private Node Power() => LeftAssociative(Percent, "^");

        private Node Percent()
        {
            var node = Sign();
            while (Accept("%")) node = new UnaryNode('%', node);
            return node;
        }

        private Node Sign()
        {
            if (Accept("-")) return new UnaryNode('-', Sign());
            if (Accept("+")) return new UnaryNode('+', Sign());
            var node = Primary();
            while (Accept(":")) node = new BinaryNode(":", node, Primary());
            return node;
        }

        private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '.' or '$' or '\\' or '?';

        private string Word()
        {
            int start = _i;
            while (_i < _f.Length && IsWord(_f[_i])) _i++;
            return _f[start.._i];
        }

        private string Quoted(char quote)
        {
            var sb = new StringBuilder();
            for (_i++; _i < _f.Length; _i++)
            {
                if (_f[_i] != quote) { sb.Append(_f[_i]); continue; }
                _i++;
                if (_i >= _f.Length || _f[_i] != quote) return sb.ToString();
                sb.Append(quote);
            }
            throw Unsupported();
        }

        private Node Primary()
        {
            Skip();
            if (_i >= _f.Length) throw Unsupported();
            char c = _f[_i];
            if (c == '"') return new ConstantNode(Quoted('"'));
            if (c == '#') return new ConstantNode(Error());
            if (c == '{') return Array();
            if (c == '(')
            {
                _i++;
                var inner = Comparison();
                Expect(")");
                return inner;
            }
            if (c == '[')
            {
                // Without a table name this is a column of the surrounding table; with "!" an external workbook.
                var specifier = Bracket();
                if (_i < _f.Length && (IsWord(_f[_i]) || _f[_i] == '!')) throw Unsupported();
                return new TableNode(null, specifier);
            }
            if (c == '\'')
            {
                var sheet = Quoted('\'');
                if (sheet.IndexOfAny(['[', ':']) >= 0) throw Unsupported();
                Expect("!");
                return SheetReference(sheet);
            }
            if (char.IsAsciiDigit(c) || c == '.') return NumberOrRows();
            if (!IsWord(c)) throw Unsupported();

            int start = _i;
            var word = Word();
            if (_i < _f.Length)
            {
                if (_f[_i] == '!') { _i++; return SheetReference(word); }
                if (_f[_i] == '(') { _i++; return new CallNode(FunctionName(word), Arguments()); }
                if (_f[_i] == '[') return new TableNode(word, Bracket());
            }
            _i = start;
            return Reference(null) ?? Name(null);
        }

        private Node SheetReference(string sheet)
        {
            if (_i < _f.Length && _f[_i] == '#') return new ConstantNode(Error());
            return Reference(sheet) ?? Name(sheet);
        }

        private Node Name(string? sheet)
        {
            var word = Word();
            if (word.Length == 0 || (_i < _f.Length && _f[_i] is '(' or '#')) throw Unsupported();
            if (sheet == null && word.Equals("TRUE", StringComparison.OrdinalIgnoreCase)) return new ConstantNode(true);
            if (sheet == null && word.Equals("FALSE", StringComparison.OrdinalIgnoreCase)) return new ConstantNode(false);
            return new NameNode(sheet, word);
        }

        private Node? Reference(string? sheet)
        {
            int start = _i;
            var first = Word();
            int afterFirst = _i;
            if (_i < _f.Length && _f[_i] == ':')
            {
                _i++;
                Word();
                // A following "!" would make this a span of sheets.
                if (_i < _f.Length && _f[_i] == '!') throw Unsupported();
                if (!(_i < _f.Length && _f[_i] is '(' or '[') && FormulaRef.TryParse(_f.AsSpan(start, _i - start), out var range)) return new ReferenceNode(sheet, range.Area);
                _i = afterFirst;
            }
            if (FormulaRef.TryParse(first, out var cell))
            {
                if (_i < _f.Length && _f[_i] == '#') throw Unsupported(); // spilled range
                return new ReferenceNode(sheet, cell.Area);
            }
            _i = start;
            return null;
        }

        private Node NumberOrRows()
        {
            int start = _i;
            if (Reference(null) is { } rows) return rows; // 1:3
            _i = start;
            return new ConstantNode(Number());
        }

        private double Number()
        {
            int start = _i;
            while (_i < _f.Length && (char.IsAsciiDigit(_f[_i]) || _f[_i] == '.')) _i++;
            if (_i < _f.Length && _f[_i] is 'E' or 'e')
            {
                int exponent = _i + 1;
                if (exponent < _f.Length && _f[exponent] is '+' or '-') exponent++;
                if (exponent < _f.Length && char.IsAsciiDigit(_f[exponent]))
                {
                    _i = exponent;
                    while (_i < _f.Length && char.IsAsciiDigit(_f[_i])) _i++;
                }
            }
            return double.TryParse(_f.AsSpan(start, _i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ? n : throw Unsupported();
        }

        private ExcelError Error()
        {
            foreach (var code in new[] { "#VALUE!", "#DIV/0!", "#REF!", "#N/A", "#NUM!", "#NAME?", "#NULL!" }) if (Accept(code)) return new ExcelError(code);
            throw Unsupported();
        }

        private string Bracket()
        {
            int start = _i, depth = 0;
            for (; _i < _f.Length; _i++)
            {
                if (_f[_i] == '\'') _i++;
                else if (_f[_i] == '[') depth++;
                else if (_f[_i] == ']' && --depth == 0) { _i++; return _f[(start + 1)..(_i - 1)]; }
            }
            throw Unsupported();
        }

        private static string FunctionName(string word)
        {
            word = word.ToUpperInvariant();
            if (word.StartsWith("_XLFN.")) word = word[6..];
            if (word.StartsWith("_XLWS.")) word = word[6..];
            return word;
        }

        private List<Node> Arguments()
        {
            var arguments = new List<Node>();
            if (Accept(")")) return arguments;
            while (true)
            {
                Skip();
                // An omitted argument counts as blank.
                arguments.Add(_i < _f.Length && _f[_i] is ',' or ')' ? new ConstantNode(null) : Comparison());
                if (Accept(")")) return arguments;
                Expect(",");
            }
        }

        private Node Array()
        {
            var rows = new List<List<object?>> { new() };
            Expect("{");
            while (true)
            {
                Skip();
                if (_i >= _f.Length) throw Unsupported();
                bool negative = Accept("-");
                Skip();
                rows[^1].Add(_f[_i] switch
                {
                    '"' => Quoted('"'),
                    '#' => Error(),
                    >= '0' and <= '9' or '.' => negative ? -Number() : Number(),
                    _ => Word().ToUpperInvariant() switch { "TRUE" => true, "FALSE" => false, _ => throw Unsupported() },
                });
                if (Accept("}")) break;
                if (Accept(";")) rows.Add(new()); else Expect(",");
            }
            if (rows.Any(r => r.Count != rows[0].Count)) throw Unsupported();
            var values = new object?[rows.Count, rows[0].Count];
            for (int r = 0; r < rows.Count; r++) for (int c = 0; c < rows[0].Count; c++) values[r, c] = rows[r][c];
            return new ArrayNode(values);
        }
    }
}
