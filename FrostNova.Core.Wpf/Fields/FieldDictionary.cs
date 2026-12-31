using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace FrostNova.Core.Wpf.Fields
{
    /// <summary>
    /// The definitions of the fields of an application by key, so that a field is the same on every screen and in every grid.
    /// </summary>
    public sealed class FieldDictionary
    {
        private readonly ConcurrentDictionary<string, FieldDefinition> _fields = new();

        /// <summary>The dictionary the controls use. Fill it before the first window is made, such as in <c>App.OnStartup</c>.</summary>
        public static FieldDictionary Default { get; } = new();

        public IReadOnlyCollection<string> Keys => [.. _fields.Keys];

        /// <summary>The definition of the key.</summary>
        /// <exception cref="KeyNotFoundException">No field has this key.</exception>
        public FieldDefinition this[string key]
            => TryGet(key, out var definition) ? definition
                : throw new KeyNotFoundException($"No field has the key '{key}'. Add it to {nameof(FieldDictionary)} before a window uses it.");

        public bool TryGet(string key, [NotNullWhen(true)] out FieldDefinition? definition) => _fields.TryGetValue(key, out definition);

        /// <summary>Adds a field.</summary>
        /// <exception cref="ArgumentException">The key is already used, or the definition makes no sense.</exception>
        public void Add(string key, FieldDefinition definition)
        {
            Check(key, definition);
            if (!_fields.TryAdd(key, definition))
                throw new ArgumentException($"The field '{key}' is already defined. Use {nameof(Replace)} to change it on purpose.", nameof(key));
        }

        /// <summary>Changes a field that is already defined. Controls that exist keep the previous definition.</summary>
        /// <exception cref="KeyNotFoundException">No field has this key.</exception>
        public void Replace(string key, FieldDefinition definition)
        {
            Check(key, definition);
            _ = this[key];
            _fields[key] = definition;
        }

        private static void Check(string key, FieldDefinition definition)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            ArgumentNullException.ThrowIfNull(definition);
            if (definition.FindProblem() is { } problem) throw new ArgumentException($"The field '{key}' is wrong. {problem}", nameof(definition));
        }
    }
}
