using System.ComponentModel;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>Reads a property of an item by its name. "Customer.Name" goes through several of them.</summary>
    internal static class MemberPath
    {
        public static object? GetValue(object? item, string? path)
        {
            if (string.IsNullOrEmpty(path)) return item;
            foreach (var name in path.Split('.'))
            {
                if (item == null) return null;
                item = TypeDescriptor.GetProperties(item).Find(name, false)?.GetValue(item);
            }
            return item;
        }

        public static string GetText(object? item, string? path) => GetValue(item, path)?.ToString() ?? string.Empty;
    }
}
