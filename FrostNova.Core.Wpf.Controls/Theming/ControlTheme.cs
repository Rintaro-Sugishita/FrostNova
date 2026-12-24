using System.Windows;
using FrostNova.Core.Wpf.Theming;

namespace FrostNova.Core.Wpf.Controls.Theming
{
    /// <summary>Provides the FrostNova.Brush.* resources to controls used in an application that has not merged them.</summary>
    internal static class ControlTheme
    {
        private const string ProbeKey = "FrostNova.Brush.Surface";

        /// <summary>
        /// Makes the control use the theme resources of its window or application. When there are none, the control
        /// gets its own ones and follows <see cref="FrostNovaTheme.Mode"/>.
        /// </summary>
        public static void Follow(FrameworkElement element)
        {
            ResourceDictionary? own = null;

            void Update()
            {
                if (own != null) element.Resources.MergedDictionaries.Remove(own);
                own = null;
                if (element.TryFindResource(ProbeKey) != null) return;
                own = FrostNovaTheme.CreateDictionary();
                element.Resources.MergedDictionaries.Add(own);
            }

            void OnChanged() => element.Dispatcher.Invoke(Update);

            var subscribed = false;
            element.Loaded += (_, _) =>
            {
                Update();
                if (subscribed) return;
                FrostNovaTheme.Changed += OnChanged;
                subscribed = true;
            };
            element.Unloaded += (_, _) =>
            {
                FrostNovaTheme.Changed -= OnChanged;
                subscribed = false;
            };
        }
    }
}
