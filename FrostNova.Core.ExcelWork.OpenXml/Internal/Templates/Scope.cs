using System.Collections;
using System.Collections.Concurrent;
using System.Data;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FrostNova.Core.ExcelWork.Internal.Templates
{
    /// <summary>The item a part of the template is filled with, inside of the items around it.</summary>
    internal sealed class Scope(object? item, Scope? parent)
    {
        public object? Item { get; } = item;
        public Scope? Parent { get; } = parent;

        /// <summary>The number of this item in its list, from 1; 0 where there is no list.</summary>
        public int Number { get; init; }
        public int Count { get; init; }

        /// <summary>A row that only fills up the space: everything in it is blank.</summary>
        public bool IsBlank { get; init; }

        /// <summary>For a group or a page: the path of the list it is a part of, and the items it has.</summary>
        public string? ListPath { get; init; }
        public List<object?>? Items { get; init; }
        public bool IsGroup { get; init; }
    }

    /// <summary>What a cell can refer to: the items of the columns, then those of the rows, then the data itself.</summary>
    internal readonly struct Scopes(Scope row, Scope? column = null)
    {
        public Scope Row { get; } = row;
        public Scope? Column { get; } = column;

        public IEnumerable<Scope> All()
        {
            for (var s = Column; s is { Parent: not null }; s = s.Parent) yield return s;
            for (var s = Row; s != null; s = s.Parent) yield return s;
        }

        public bool IsBlank => All().Any(s => s.IsBlank);
        public Scope? Listed => All().FirstOrDefault(s => s.Number > 0);
    }

    /// <summary>Finds values in objects, dictionaries, tables and JSON.</summary>
    internal static class DataReader
    {
        private static readonly ConcurrentDictionary<Type, Dictionary<string, Func<object, object?>>> Members = new();
        private static readonly ConditionalWeakTable<IEnumerable, List<object?>> Lists = new();

        /// <summary>Bring the values of JSON and databases into ordinary ones.</summary>
        public static object? Plain(object? value) => value switch
        {
            DBNull => null,
            JsonDocument d => Plain(d.RootElement),
            JsonNode n => Plain(JsonSerializer.SerializeToElement(n)),
            JsonElement e => e.ValueKind switch
            {
                JsonValueKind.String => e.GetString(),
                JsonValueKind.Number => e.TryGetDecimal(out var d) ? d : e.GetDouble(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                _ => e,
            },
            _ => value,
        };

        public static bool TryMember(object? item, string name, out object? value)
        {
            value = null;
            switch (item)
            {
                case null: return false;
                case JsonElement { ValueKind: JsonValueKind.Object } e:
                    if (!e.TryGetProperty(name, out var property))
                    {
                        var similar = e.EnumerateObject().Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Take(1).ToList();
                        if (similar.Count == 0) return false;
                        property = similar[0].Value;
                    }
                    value = Plain(property);
                    return true;
                case JsonElement: return false;
                case DataRowView v: return TryMember(v.Row, name, out value);
                case DataRow r:
                    if (!r.Table.Columns.Contains(name)) return false;
                    value = Plain(r[name]);
                    return true;
                case DataSet s:
                    if (!s.Tables.Contains(name)) return false;
                    value = s.Tables[name];
                    return true;
                case IDictionary d:
                    foreach (DictionaryEntry entry in d)
                    {
                        if (!string.Equals(Convert.ToString(entry.Key, CultureInfo.InvariantCulture), name, StringComparison.OrdinalIgnoreCase)) continue;
                        value = Plain(entry.Value);
                        return true;
                    }
                    return false;
                case IDictionary<string, object?> d: // ExpandoObject
                    if (!d.TryGetValue(name, out value)) return false;
                    value = Plain(value);
                    return true;
            }
            var members = Members.GetOrAdd(item.GetType(), Find);
            if (!members.TryGetValue(name, out var read)) return false;
            value = Plain(read(item));
            return true;
        }

        private static Dictionary<string, Func<object, object?>> Find(Type type)
        {
            var result = new Dictionary<string, Func<object, object?>>(StringComparer.OrdinalIgnoreCase);
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
            foreach (var p in type.GetProperties(flags).Where(p => p.CanRead && p.GetIndexParameters().Length == 0)) result.TryAdd(p.Name, p.GetValue);
            foreach (var f in type.GetFields(flags)) result.TryAdd(f.Name, f.GetValue);
            return result;
        }

        /// <summary>The value for a key or position, as in Sales[Month].</summary>
        public static bool TryIndex(object? item, object? key, out object? value)
        {
            value = null;
            if (key == null || item == null) return false;
            if (key is not string && AsList(item) is { } list)
            {
                int i = Convert.ToInt32(key, CultureInfo.InvariantCulture);
                // A list that is too short has nothing there, like a cell without an entry.
                value = i >= 0 && i < list.Count ? list[i] : null;
                return true;
            }
            if (item is IDictionary d)
            {
                value = d.Contains(key) ? Plain(d[key]) : TryMember(item, Name(key), out var found) ? found : null;
                return true;
            }
            if (item is JsonElement { ValueKind: JsonValueKind.Object })
            {
                TryMember(item, Name(key), out value);
                return true;
            }
            return TryMember(item, Name(key), out value);

            static string Name(object key) => Convert.ToString(key, CultureInfo.InvariantCulture)!;
        }

        /// <summary>The items when the value is a list; null for anything else.</summary>
        public static List<object?>? AsList(object? value) => value switch
        {
            null or string or byte[] or IDictionary or IDictionary<string, object?> or Stream => null,
            JsonElement e => e.ValueKind == JsonValueKind.Array ? [.. e.EnumerateArray().Select(i => Plain(i))] : null,
            DataTable t => [.. t.Rows.Cast<DataRow>()],
            // An iterator must not run again for every cell that asks for it.
            IEnumerable all => Lists.GetValue(all, a => a.Cast<object?>().Select(Plain).ToList()),
            _ => null,
        };

    }
}
