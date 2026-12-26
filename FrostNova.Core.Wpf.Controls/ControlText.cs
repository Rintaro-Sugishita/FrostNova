using System.Globalization;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>
    /// Texts shown by the controls, and the names screen readers announce. They are Japanese when
    /// <see cref="CultureInfo.CurrentUICulture"/> is, and English otherwise. Set the culture before the first control is shown.
    /// </summary>
    public static class ControlText
    {
        public static string Cancel => Get("Cancel", "キャンセル");
        public static string Clear => Get("Clear", "クリア");
        internal static string RangeSeparator => Get(" – ", " ～ ");
        public static string Close => Get("Close", "閉じる");
        public static string Remove => Get("Remove", "削除");
        public static string Recent => Get("Recent", "最近使用");
        public static string All => Get("All", "すべて");
        public static string Search => Get("Search", "検索");
        public static string NoMatches => Get("No matches", "一致する項目がありません");
        public static string SelectDate => Get("Select a date", "日付を選択");
        public static string OpenCalendar => Get("Open calendar", "カレンダーを開く");
        public static string Previous => Get("Previous", "前へ");
        public static string Next => Get("Next", "次へ");
        public static string Increase => Get("Increase", "増やす");
        public static string Decrease => Get("Decrease", "減らす");
        public static string Busy => Get("Please wait...", "処理中...");
        public static string SelectColor => Get("Select a color", "色を選択");
        public static string SaturationAndLightness => Get("Saturation and lightness", "彩度と明度");
        public static string Hue => Get("Hue", "色相");
        public static string Saturation => Get("Saturation", "彩度");
        public static string Lightness => Get("Lightness", "明度");
        public static string Opacity => Get("Opacity", "不透明度");
        public static string Red => Get("Red", "赤");
        public static string Green => Get("Green", "緑");
        public static string Blue => Get("Blue", "青");
        public static string OldColor => Get("Original color", "元の色");
        public static string NewColor => Get("Selected color", "選択中の色");
        public static string SelectTime => Get("Select a time", "時刻を選択");
        public static string Hour => Get("Hour", "時");
        public static string Minute => Get("Minute", "分");
        public static string Second => Get("Second", "秒");
        public static string IncreaseHour => Get("Increase hour", "時を増やす");
        public static string DecreaseHour => Get("Decrease hour", "時を減らす");
        public static string IncreaseMinute => Get("Increase minute", "分を増やす");
        public static string DecreaseMinute => Get("Decrease minute", "分を減らす");
        public static string IncreaseSecond => Get("Increase second", "秒を増やす");
        public static string DecreaseSecond => Get("Decrease second", "秒を減らす");

        private static string Get(string english, string japanese)
            => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja" ? japanese : english;
    }
}
