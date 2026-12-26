using System.Collections;
using System.Globalization;

namespace FrostNova.Core.ExcelWork.Internal.Calculation
{
    /// <summary>A row or column of values that is searched repeatedly, with indexes built when they pay off.</summary>
    internal sealed class LookupList : IReadOnlyList<object?>
    {
        private readonly object?[] _values;
        private int _searches;
        private Dictionary<object, List<int>>? _positions;
        private readonly Dictionary<(Type, int), int[]?> _sorted = new();

        public LookupList(object?[,] values)
        {
            IsLine = values.GetLength(0) == 1 || values.GetLength(1) == 1;
            _values = new object?[values.Length];
            int i = 0;
            foreach (var value in values) _values[i++] = value;
        }

        private LookupList(object?[] values) => (_values, IsLine) = (values, true);

        /// <summary>The same values, last one first.</summary>
        public LookupList Reversed()
        {
            var values = (object?[])_values.Clone();
            Array.Reverse(values);
            return new LookupList(values);
        }

        /// <summary>False for a block of several rows and columns.</summary>
        public bool IsLine { get; }
        public int Count => _values.Length;
        public object? this[int index] => _values[index];
        public IEnumerator<object?> GetEnumerator() => ((IEnumerable<object?>)_values).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => _values.GetEnumerator();

        /// <summary>What equal values have in common. Texts that differ only in width or kana type share it too, although they may not be equal.</summary>
        private static object Key(object value) => value switch
        {
            string s => CultureInfo.InvariantCulture.CompareInfo.GetSortKey(s, CompareOptions.IgnoreCase | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreWidth),
            double d => Values.Round15(d),
            _ => value,
        };

        /// <summary>The first position of a value, or -1.</summary>
        public int IndexOf(object wanted)
        {
            if (_positions == null)
            {
                if (++_searches < 4 || _values.Length < 32)
                {
                    for (int i = 0; i < _values.Length; i++) if (Matches(i)) return i;
                    return -1;
                }
                _positions = new Dictionary<object, List<int>>();
                for (int i = 0; i < _values.Length; i++)
                {
                    if (_values[i] is not { } value) continue;
                    var key = Key(value);
                    if (_positions.TryGetValue(key, out var list)) list.Add(i); else _positions[key] = [i];
                }
            }
            return _positions.TryGetValue(Key(wanted), out var candidates) ? candidates.FindIndex(Matches) is >= 0 and var n ? candidates[n] : -1 : -1;

            bool Matches(int i) => _values[i] is { } v && v.GetType() == wanted.GetType() && Values.AreEqual(v, wanted);
        }

        /// <summary>
        /// The first position of a value or, failing that, of the next smaller (-1) or larger (1) one as XMATCH sees it:
        /// numbers come before texts, then logical values, errors and blanks. Returns -1 if there is none.
        /// </summary>
        public int Nearest(object? wanted, int mode)
        {
            int best = -1;
            for (int i = 0; i < _values.Length; i++)
            {
                int order = Order(_values[i], wanted);
                if (order == 0) return i;
                if (mode != 0 && order * mode > 0 && (best < 0 || Order(_values[i], _values[best]) * mode < 0)) best = i;
            }
            return best;

            static int Rank(object? value) => value switch { double => 0, string => 1, bool => 2, ExcelError => 3, _ => 4 };
            static int Order(object? a, object? b)
            {
                if (Rank(a) != Rank(b)) return Rank(a).CompareTo(Rank(b));
                if (a is not ExcelError x) return a == null ? 0 : Values.Compare(a, b);
                return Number(x).CompareTo(Number((ExcelError)b!));
            }
            static int Number(ExcelError error) => Array.IndexOf(["#NULL!", "#DIV/0!", "#VALUE!", "#REF!", "#NAME?", "#NUM!", "#N/A"], error.Code) is >= 0 and var i ? i : throw new UnsupportedFormulaException("The order of these errors is not known.");
        }

        /// <summary>
        /// The last position in ascending (1) or descending (-1) values that is not beyond the wanted one, or -1.
        /// Null when the values are not sorted that way.
        /// </summary>
        public int? LastNotBeyond(object wanted, int direction)
        {
            var key = (wanted.GetType(), direction);
            if (!_sorted.TryGetValue(key, out var positions))
            {
                // Values of other types are passed over.
                positions = Enumerable.Range(0, _values.Length).Where(i => _values[i]?.GetType() == key.Item1).ToArray();
                for (int i = 1; i < positions.Length; i++)
                {
                    if (Values.Compare(_values[positions[i - 1]], _values[positions[i]]) * direction <= 0) continue;
                    positions = null;
                    break;
                }
                _sorted[key] = positions;
            }
            if (positions == null) return null;
            int low = 0, high = positions.Length;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (Values.Compare(_values[positions[middle]], wanted) * direction <= 0) low = middle + 1; else high = middle;
            }
            return low == 0 ? -1 : positions[low - 1];
        }
    }
}
