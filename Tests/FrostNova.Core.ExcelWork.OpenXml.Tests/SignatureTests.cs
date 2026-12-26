using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;
using FrostNova.Core.ExcelWork.Internal.Signing;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Digital signatures, checked with the XML signatures of .NET besides the reader of the library.</summary>
public sealed class SignatureTests : IDisposable
{
    private static readonly X509Certificate2 Rsa = Certificate("山田 太郎", isCurve: false), Curve = Certificate("Hanako", isCurve: true);

    private readonly TemplateFile _file = new();

    public void Dispose() => _file.Dispose();

    private static X509Certificate2 Certificate(string name, bool isCurve)
    {
        var request = isCurve
            ? new CertificateRequest($"CN={name}, O=\"Test, Inc.\"", ECDsa.Create(ECCurve.NamedCurves.nistP256), HashAlgorithmName.SHA256)
            : new CertificateRequest($"CN={name}, O=\"Test, Inc.\"", RSA.Create(2048), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    private byte[] Workbook(Action<ExcelOperator>? change = null, string password = "")
    {
        using var excel = new ExcelOperator(_file.Path);
        change?.Invoke(excel);
        using var stream = new MemoryStream();
        excel.SaveAs(stream, password);
        return stream.ToArray();
    }

    private static Dictionary<string, byte[]> Entries(byte[] file)
    {
        using var zip = new ZipArchive(new MemoryStream(file));
        return zip.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var stream = e.Open();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        });
    }

    /// <summary>Change a file behind the back of the signature.</summary>
    private static byte[] Tamper(byte[] file, string name, Func<string, string> change)
    {
        var entries = Entries(file);
        entries[name] = Encoding.UTF8.GetBytes(change(entries.TryGetValue(name, out var old) ? Encoding.UTF8.GetString(old) : ""));
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in entries)
            {
                using var target = zip.CreateEntry(path).Open();
                target.Write(content);
            }
        }
        return stream.ToArray();
    }

    private static string SignaturePath(byte[] file) => Entries(file).Keys.First(k => k.StartsWith("_xmlsignatures/sig"));

    [Theory]
    [InlineData(false, "SHA256")]
    [InlineData(false, "SHA384")]
    [InlineData(true, "SHA512")]
    public void Sign_IsValidForOtherReaders(bool isCurve, string hash)
    {
        var certificate = isCurve ? Curve : Rsa;
        var time = new DateTimeOffset(2026, 4, 1, 9, 30, 0, TimeSpan.FromHours(9));
        var original = Workbook();
        var file = ExcelSignatures.Sign(original, certificate, new SignatureOptions { Purpose = "承認 & <確認>\n", Role = "部長", Time = time, HashAlgorithm = new HashAlgorithmName(hash) });

        var signature = Assert.Single(ExcelSignatures.Read(file));
        Assert.Empty(signature.Problems);
        Assert.Empty(signature.Uncovered);
        Assert.True(signature.IsValid);
        Assert.Equal((certificate.Thumbprint, "承認 & <確認>\n", "部長", time), (signature.Certificate!.Thumbprint, signature.Purpose, signature.Role, signature.Time!.Value));
        Assert.Null(signature.Line);
        // Nobody vouches for a certificate made here.
        Assert.False(signature.IsTrusted(new X509ChainPolicy { RevocationMode = X509RevocationMode.NoCheck }));

        var after = Entries(file);
        Assert.All(Entries(original).Where(e => e.Key is not ("_rels/.rels" or "[Content_Types].xml")), e => Assert.Equal(e.Value, after[e.Key]));

        var document = new XmlDocument { PreserveWhitespace = true };
        document.LoadXml(Encoding.UTF8.GetString(after[SignaturePath(file)]));
        if (isCurve) return; // .NET does not know ECDSA in XML.
        var check = new SignedXml(document);
        check.LoadXml(document.DocumentElement!);
        Assert.True(check.CheckSignature(certificate, verifySignatureOnly: true));
    }

    [Fact]
    public void SeveralSigners_StayValid()
    {
        var file = ExcelSignatures.Sign(ExcelSignatures.Sign(Workbook(), Rsa), Curve);
        var signatures = ExcelSignatures.Read(file);
        Assert.Equal(["山田 太郎", "Hanako"], signatures.Select(s => s.SignerName));
        Assert.All(signatures, s => Assert.True(s.IsValid, string.Join("; ", s.Problems)));
    }

    [Fact]
    public void ChangedContent_IsFound()
    {
        var file = ExcelSignatures.Sign(Workbook(), Rsa, new SignatureOptions { Purpose = "approved" });
        void Fails(byte[] changed, string problem) => Assert.Contains(Assert.Single(ExcelSignatures.Read(changed)).Problems, p => p.Contains(problem));
        var sheet = Entries(file).Keys.First(k => k.StartsWith("xl/worksheets/sheet"));
        Fails(Tamper(file, sheet, x => x.Replace("</x:worksheet>", " </x:worksheet>").Replace("</worksheet>", " </worksheet>")), "changed after signing");
        Fails(Tamper(file, SignaturePath(file), x => x.Replace("approved", "rejected")), "changed after signing");
        Fails(Tamper(file, "xl/_rels/workbook.xml.rels", x => x.Replace("/styles\"", "/theme\"")), "changed after signing");
        // The certificate of someone else in place of the signer's.
        Fails(Tamper(file, SignaturePath(file), x => x.Replace(Convert.ToBase64String(Rsa.RawData), Convert.ToBase64String(Curve.RawData))), "does not match its certificate");
        // A second object with the id of a signed one.
        var broken = Assert.Single(ExcelSignatures.Read(Tamper(file, SignaturePath(file), x => x.Replace("</Signature>", "<Object Id=\"idOfficeObject\"><SignatureInfoV1 xmlns=\"http://schemas.microsoft.com/office/2006/digsig\"><SignatureComments>forged</SignatureComments></SignatureInfoV1></Object></Signature>"))));
        Assert.False(broken.IsValid);
        Assert.Null(broken.Purpose);
    }

    /// <summary>The same cases were opened in Excel, which rejects the first two and accepts the others.</summary>
    [Theory]
    [InlineData("http://schemas.openxmlformats.org/officeDocument/2006/relationships/comments", false)]
    [InlineData("http://schemas.microsoft.com/office/2017/10/relationships/person", false)]
    [InlineData("http://schemas.openxmlformats.org/officeDocument/2006/relationships/customXml", true)]
    [InlineData("http://example.com/other", true)]
    public void AddedParts_CountIfOfficeKnowsThem(string type, bool isValid)
    {
        var file = ExcelSignatures.Sign(Workbook(), Rsa);
        var changed = Tamper(file, "xl/_rels/workbook.xml.rels", x => x.Replace("</Relationships>", $"<Relationship Id=\"added\" Type=\"{type}\" Target=\"http://example.com/\" TargetMode=\"External\"/></Relationships>"));
        var signature = Assert.Single(ExcelSignatures.Read(changed));
        Assert.Equal(isValid, signature.IsValid);
        Assert.Equal(isValid ? ["http://example.com/"] : [], signature.Uncovered);
    }

    [Fact]
    public void SavingAgain_AndRemove_LeaveNoTrace()
    {
        var original = Workbook();
        var signed = ExcelSignatures.Sign(original, Rsa);
        var removed = ExcelSignatures.Remove(signed);
        Assert.Empty(ExcelSignatures.Read(removed));
        Assert.Equal(Entries(original).Keys.Order(), Entries(removed).Keys.Order());

        using var excel = new ExcelOperator();
        excel.Open(new MemoryStream(signed));
        using var stream = new MemoryStream();
        excel.SaveAs(stream);
        Assert.DoesNotContain(Entries(stream.ToArray()), e => e.Key.StartsWith("_xmlsignatures") || Encoding.UTF8.GetString(e.Value).Contains("digital-signature"));
    }

    [Fact]
    public void EncryptedFile_StaysEncrypted()
    {
        var file = ExcelSignatures.Sign(Workbook(password: "pw"), Rsa, password: "pw");
        Assert.Throws<ExcelPasswordException>(() => ExcelSignatures.Read(file));
        Assert.True(Assert.Single(ExcelSignatures.Read(file, "pw")).IsValid);
        Assert.Empty(ExcelSignatures.Read(ExcelSignatures.Remove(file, "pw"), "pw"));
    }

    [Fact]
    public void WrongUse_IsRejected()
    {
        var file = Workbook();
        using var open = X509CertificateLoader.LoadCertificate(Rsa.RawData);
        Assert.Throws<ArgumentException>(() => ExcelSignatures.Sign(file, open));
        Assert.Throws<NotSupportedException>(() => ExcelSignatures.Sign(file, Rsa, new SignatureOptions { HashAlgorithm = HashAlgorithmName.MD5 }));
        Assert.Throws<ArgumentException>(() => ExcelSignatures.Sign(file, Rsa, new SignatureOptions { Purpose = new string('x', 256) }));
        Assert.Throws<ArgumentException>(() => ExcelSignatures.Sign(file, Rsa, new SignatureOptions { Text = "no line" }));
        Assert.Throws<ArgumentException>(() => ExcelSignatures.Sign(file, Rsa, new SignatureOptions { Line = Guid.NewGuid() }));
        Assert.Empty(ExcelSignatures.Read(file));
    }

    [Theory]
    [InlineData("<a:x xmlns:a='u:a' xmlns='u:d' b='1' a:c=\"&quot;&#9;&#10;&lt;'&gt;\" a='2'><y xmlns=''/><a:z xmlns:a='u:a' xmlns:q='u:q'>t&gt;&amp;&#13;<![CDATA[<c>]]></a:z><!--n--><?p  i ?></a:x>")]
    [InlineData("<r xmlns:n0='u:0' xml:lang='ja' xml:space='preserve'> <m xmlns:n1='u:1'><n0:k n1:v='1' z='あ𠮷'/></m> </r>")]
    public void Canonical_EqualsDotNet(string xml)
    {
        foreach (var (transform, name) in new (Transform, string)[] { (new XmlDsigC14NTransform(), Canonical.Inclusive), (new XmlDsigC14NWithCommentsTransform(), Canonical.Inclusive + "#WithComments"), (new XmlDsigExcC14NTransform(), Canonical.Exclusive) })
        {
            var document = Canonical.Load(Encoding.UTF8.GetBytes(xml));
            transform.LoadInput(document);
            using var expected = new MemoryStream();
            ((Stream)transform.GetOutput(typeof(Stream))).CopyTo(expected);
            Assert.Equal(Encoding.UTF8.GetString(expected.ToArray()), Encoding.UTF8.GetString(Canonical.Write(document, name)));
        }
    }

    [Fact]
    public void SignatureLines_AreKeptMovedCopiedAndRemoved()
    {
        var options = new SignatureLineOptions { SignerName = "山田 & 太郎", SignerTitle = "代表取締役", SignerEmail = "a@example.com", Instructions = "Check <first>", AllowsComments = false, ShowsDate = false };
        var file = Workbook(excel =>
        {
            var sheet = excel.GetSheet("Report");
            sheet.GetRange("B20").SetComment("note");
            sheet.GetRange("B30").AddSignatureLine(options);
            sheet.GetRange("F30").AddSignatureLine(width: 300, height: 150);
            sheet.InsertRow(5);
            excel.CopySheet("Report");
        });
        TemplateFile.AssertValid(Store(file));
        using var again = new ExcelOperator();
        again.Open(new MemoryStream(file));
        var report = again.GetSheet("Report");
        var lines = report.GetSignatureLines();
        Assert.Equal(["B31", "F31"], lines.Select(l => l.Cell.Address));
        Assert.Equal([options, new SignatureLineOptions()], lines.Select(l => l.Options));
        var copies = again.GetSheet(again.GetSheetNames().First(n => n.StartsWith("Report") && n != "Report")).GetSignatureLines();
        Assert.Equal(4, lines.Concat(copies).Select(l => l.Id).Distinct().Count());

        int images = report.GetRange("A1").SheetContext.Part.VmlDrawingParts.Sum(p => p.ImageParts.Count());
        lines[0].Remove();
        Assert.Equal(lines[1].Id, Assert.Single(report.GetSignatureLines()).Id);
        Assert.Equal(images - 1, report.GetRange("A1").SheetContext.Part.VmlDrawingParts.Sum(p => p.ImageParts.Count()));
        Assert.Equal("note", report.GetRange("B21").Comment!.Text);
    }

    private string Store(byte[] file)
    {
        File.WriteAllBytes(_file.Path, file);
        return _file.Path;
    }

    [Fact]
    public void SignatureLine_CanBeSignedOnce()
    {
        Guid first = default, second = default;
        var file = Workbook(excel =>
        {
            first = excel.GetSheet("Report").GetRange("B30").AddSignatureLine(new SignatureLineOptions { SignerName = "Taro" }).Id;
            second = excel.GetSheet("Report").GetRange("F30").AddSignatureLine().Id;
        });
        file = ExcelSignatures.Sign(file, Rsa, new SignatureOptions { Line = first });
        file = ExcelSignatures.Sign(file, Curve, new SignatureOptions { Line = second, Text = "H. Sato" });
        var signatures = ExcelSignatures.Read(file);
        Assert.Equal([(first, "山田 太郎"), (second, "H. Sato")], signatures.Select(s => (s.Line!.Value, s.Text)));
        Assert.All(signatures, s => Assert.True(s.IsValid, string.Join("; ", s.Problems)));
        Assert.Throws<InvalidOperationException>(() => ExcelSignatures.Sign(file, Rsa, new SignatureOptions { Line = first }));

        // Both pictures of the line belong to the signature.
        var xml = Encoding.UTF8.GetString(Entries(file)[SignaturePath(file)]);
        Assert.Contains("URI=\"#idValidSigLnImg\"", xml);
        Assert.Contains("URI=\"#idInvalidSigLnImg\"", xml);
    }

    [Fact]
    public void SignatureLine_IsPrinted()
    {
        using var excel = new ExcelOperator();
        excel.Open();
        var sheet = excel.GetSheet(1);
        sheet.GetRange("B4").AddSignatureLine(new SignatureLineOptions { SignerName = "Taro" });
        using var stream = new MemoryStream();
        var image = sheet.SaveImage(stream);
        Assert.Empty(image.Omissions);
        Assert.True(image.Width >= 300 && image.Height >= 128);
        using var signed = new ExcelOperator();
        using var saved = new MemoryStream();
        excel.SaveAs(saved);
        signed.Open(new MemoryStream(ExcelSignatures.Sign(saved.ToArray(), Rsa)));
        Assert.Contains(signed.SavePdf(new MemoryStream()).Omissions, o => o.Contains("without their signatures"));
    }
}
