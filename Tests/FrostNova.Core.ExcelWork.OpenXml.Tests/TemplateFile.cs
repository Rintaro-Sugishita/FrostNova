using System.IO.Compression;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>
/// A temporary copy of the test template. <see cref="Edit"/> saves through the library and validates the result.
/// </summary>
public sealed class TemplateFile : IDisposable
{
    private static readonly string Source = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "template.xlsx");

    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

    public TemplateFile() => File.Copy(Source, Path);

    public void Dispose() => File.Delete(Path);

    /// <summary>Open, edit, save, and check that the file is still valid.</summary>
    public void Edit(Action<ExcelOperator> edit)
    {
        using (var excel = new ExcelOperator(Path))
        {
            edit(excel);
            excel.Save();
        }
        AssertValid(Path);
    }

    public void EditReport(Action<Sheet> edit) => Edit(excel => edit(excel.GetSheet("Report")));

    /// <summary>Fails when the schema validator finds an error that the original template does not have.</summary>
    public static void AssertValid(string path)
    {
        static HashSet<string> Errors(string file)
        {
            using var document = SpreadsheetDocument.Open(file, false);
            return new OpenXmlValidator(FileFormatVersions.Microsoft365).Validate(document).Select(e => $"{e.Part?.Uri} {e.Path?.XPath}: {e.Description}").ToHashSet();
        }
        var errors = string.Join("\n", Errors(path).Except(Errors(Source)));
        Assert.True(errors.Length == 0, errors);
    }

    /// <summary>The XML of one part of the saved file.</summary>
    public XElement Xml(string part) => Read(Path, part);

    public static XElement OriginalXml(string part) => Read(Source, part);

    private static XElement Read(string file, string part)
    {
        using var zip = ZipFile.OpenRead(file);
        using var stream = zip.GetEntry(part)!.Open();
        return XDocument.Load(stream).Root!;
    }

    public static Dictionary<string, byte[]> Entries(string file)
    {
        using var zip = ZipFile.OpenRead(file);
        return zip.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var stream = e.Open();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        });
    }

    public Dictionary<string, byte[]> Entries() => Entries(Path);

    public static Dictionary<string, byte[]> OriginalEntries() => Entries(Source);
}

/// <summary>Namespace-independent access to XML in assertions.</summary>
internal static class XmlExtensions
{
    public static IEnumerable<XElement> All(this XElement root, string localName) => root.DescendantsAndSelf().Where(e => e.Name.LocalName == localName);

    public static XElement Cell(this XElement sheet, string address) => sheet.All("c").Single(c => (string?)c.Attribute("r") == address);

    /// <summary>A text form that ignores prefixes, attribute order and declarations, which carry no meaning.</summary>
    public static string Normalize(this XElement root) => string.Concat(root.DescendantsAndSelf().Select(e =>
        $"<{e.Name} {string.Join(' ', e.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => $"{a.Name}={a.Value}").Order())}>{(e.HasElements ? "" : e.Value)}"));

    public static string? Formula(this XElement sheet, string address) => sheet.Cell(address).All("f").SingleOrDefault()?.Value;
}
