using FrostNova.Core.Wpf.AttachedProperties;
using FrostNova.Core.Wpf.Fields;

namespace FrostNova.Core.Wpf.Controls.Sample;

/// <summary>The fields of the sample. Constants let the compiler find mistyped keys.</summary>
public static class SampleFields
{
    public const string BookCode = nameof(BookCode);
    public const string Title = nameof(Title);
    public const string TitleKana = nameof(TitleKana);
    public const string ShelfCode = nameof(ShelfCode);
    public const string Price = nameof(Price);
    public const string LentOn = nameof(LentOn);
    public const string LentAt = nameof(LentAt);
    public const string ReturnedAt = nameof(ReturnedAt);
    public const string BoughtOn = nameof(BoughtOn);
    public const string LendingState = nameof(LendingState);

    public const string Weight = nameof(Weight);
    public const string PublishedIn = nameof(PublishedIn);
    public const string ReadingTime = nameof(ReadingTime);
    public const string Publisher = nameof(Publisher);

    /// <summary>Called once when the application starts.</summary>
    public static void Register()
    {
        var fields = FieldDictionary.Default;
        fields.Add(BookCode, Field.DigitCode(8) with { Header = "図書コード", ColumnWidth = 90 });
        fields.Add(Title, Field.Text(40) with { Header = "書名", ColumnWidth = 190 });
        fields.Add(TitleKana, Field.Text(40) with { Header = "書名カナ", ColumnWidth = 150, CharTypes = AllowedCharTypes.Katakana, AllowedChars = "　" });
        fields.Add(ShelfCode, Field.Code(6) with { Header = "棚コード", ColumnWidth = 90, AllowedChars = "-", HasButton = true });
        fields.Add(Price, Field.Number(7) with { Header = "価格", ColumnWidth = 80, Minimum = 0 });
        fields.Add(LentOn, Field.DateTime("yyyy年M月d日(ddd)") with { Header = "貸出日", ColumnWidth = 170 });
        fields.Add(ReturnedAt, Field.DateTime("yy/MM/dd HH:mm") with { Header = "返却日時", ColumnWidth = 160, MinuteStep = 15 });
        fields.Add(BoughtOn, Field.DateTime("gy年M月d日") with { Header = "購入日", ColumnWidth = 155 });
        fields.Add(LentAt, Field.DateTime("H時mm分") with { Header = "貸出時刻", ColumnWidth = 100, MinuteStep = 15 });
        fields.Add(LendingState, Field.Choice((0, "在庫"), (1, "貸出中"), (2, "修理中")) with { Header = "状態", ColumnWidth = 90 });
        fields.Add(Weight, Field.Number(3, 2) with { Header = "重さ(kg)", ColumnWidth = 70, NumberFormat = "0.##" });
        fields.Add(PublishedIn, Field.DateTime(DateTimeFormatType.yyyyMM) with { Header = "出版年月", ColumnWidth = 75 });
        fields.Add(ReadingTime, Field.DateTime(DateTimeFormatType.mmss) with { Header = "朗読(分:秒)", ColumnWidth = 85 });
        // 候補は画面から ItemsSource で渡す。ここでは値と表示に使うプロパティだけを決める
        fields.Add(Publisher, Field.Choice(nameof(SamplePublisher.Id), nameof(SamplePublisher.Name)) with { Header = "出版社", ColumnWidth = 110 });
    }
}
