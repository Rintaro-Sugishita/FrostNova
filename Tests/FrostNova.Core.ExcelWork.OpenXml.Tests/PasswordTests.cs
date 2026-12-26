using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Password-protected save, checked with a separate minimal reader of the encrypted format.</summary>
public sealed class PasswordTests : IDisposable
{
    private readonly TemplateFile _file = new();
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

    public void Dispose()
    {
        _file.Dispose();
        File.Delete(_path);
    }

    /// <summary>Decrypting yields the same workbook a normal save writes.</summary>
    [Theory]
    [InlineData("secret")]
    [InlineData("パスワード🔑 1")]
    public void SaveAs_WithPassword_CanBeDecrypted(string password)
    {
        using (var excel = new ExcelOperator(_file.Path))
        {
            excel.GetSheet("Report").SetValue("B4", 5);
            excel.SaveAs(_path, password);
            excel.Save();
        }
        var package = Decrypt(File.ReadAllBytes(_path), password);
        Assert.NotNull(package);
        File.WriteAllBytes(_path, package);
        TemplateFile.AssertValid(_path);
        var (expected, actual) = (_file.Entries(), TemplateFile.Entries(_path));
        Assert.Equal(expected.Keys.Order(), actual.Keys.Order());
        Assert.All(expected, e => Assert.Equal(e.Value, actual[e.Key]));
    }

    [Fact]
    public void WrongPassword_IsRejected()
    {
        using (var excel = new ExcelOperator(_file.Path)) excel.SaveAs(_path, "secret");
        Assert.Null(Decrypt(File.ReadAllBytes(_path), "Secret"));
    }

    /// <summary>Above about 7 MB the container needs further tables to locate its content.</summary>
    [Fact]
    public void LargeFile_CanBeDecrypted()
    {
        using (var excel = new ExcelOperator(_file.Path))
        {
            var noise = new byte[17_000_000];
            new Random(1).NextBytes(noise);
            var part = excel.Document.AddExtendedPart("http://example.com/noise", "application/octet-stream", "bin");
            using (var stream = part.GetStream(FileMode.Create)) stream.Write(noise);
            excel.SaveAs(_path, "secret");
        }
        var package = Decrypt(File.ReadAllBytes(_path), "secret");
        File.WriteAllBytes(_path, package!);
        Assert.Contains(TemplateFile.Entries(_path).Values, v => v.Length == 17_000_000);
    }

    [Fact]
    public void Open_EncryptedFile_NeedsThePassword()
    {
        using (var excel = new ExcelOperator(_file.Path)) excel.SaveAs(_path, "secret");
        Assert.Throws<ExcelPasswordException>(() => new ExcelOperator(_path));
        using var opened = new ExcelOperator();
        opened.Open(_path, "secret");
        Assert.NotEmpty(opened.GetSheetNames());
    }

    [Fact]
    public void TooLongPassword_IsRefusedAndWritesNothing()
    {
        using var excel = new ExcelOperator(_file.Path);
        Assert.Throws<ArgumentException>(() => excel.SaveAs(_path, new string('x', 256)));
        Assert.False(File.Exists(_path));
    }

    /// <summary>Decrypt a file, checking password and integrity. Null when the password is wrong.</summary>
    private static byte[]? Decrypt(byte[] file, string password)
    {
        var streams = ReadCompoundFile(file);
        var info = XDocument.Parse(Encoding.UTF8.GetString(streams["EncryptionInfo"], 8, streams["EncryptionInfo"].Length - 8)).Root!;
        byte[] Attribute(string element, string name) => Convert.FromBase64String((string)info.Descendants().Single(e => e.Name.LocalName == element).Attribute(name)!);

        var salt = Attribute("encryptedKey", "saltValue");
        var hash = SHA512.HashData([.. salt, .. Encoding.Unicode.GetBytes(password)]);
        for (int i = 0; i < 100000; i++) hash = SHA512.HashData([.. BitConverter.GetBytes(i), .. hash]);
        byte[] Unprotect(string name, string blockKey) => Aes(SHA512.HashData([.. hash, .. Convert.FromHexString(blockKey)])[..32], salt, Attribute("encryptedKey", name));

        var verifier = Unprotect("encryptedVerifierHashInput", "FEA7D2763B4B9E79");
        if (!SHA512.HashData(verifier).SequenceEqual(Unprotect("encryptedVerifierHashValue", "D7AA0F6D3061344E"))) return null;
        var key = Unprotect("encryptedKeyValue", "146E0BE7ABACD0D6");

        var dataSalt = Attribute("keyData", "saltValue");
        byte[] Vector(byte[] blockKey) => SHA512.HashData([.. dataSalt, .. blockKey])[..16];
        var data = streams["EncryptedPackage"];
        var hmacKey = Aes(key, Vector(Convert.FromHexString("5FB2AD010CB9E1F6")), Attribute("dataIntegrity", "encryptedHmacKey"));
        Assert.Equal(HMACSHA512.HashData(hmacKey, data), Aes(key, Vector(Convert.FromHexString("A0677F02B22C8433")), Attribute("dataIntegrity", "encryptedHmacValue")));

        var result = new MemoryStream();
        for (int i = 0; 8 + i * 4096 < data.Length; i++) result.Write(Aes(key, Vector(BitConverter.GetBytes(i)), data[(8 + i * 4096)..Math.Min(data.Length, 8 + (i + 1) * 4096)]));
        return result.ToArray()[..(int)BinaryPrimitives.ReadInt64LittleEndian(data)];
    }

    private static byte[] Aes(byte[] key, byte[] vector, byte[] data)
    {
        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = key;
        return aes.DecryptCbc(data, vector, PaddingMode.None);
    }

    /// <summary>All streams of a compound file by name, found by following its allocation tables.</summary>
    private static Dictionary<string, byte[]> ReadCompoundFile(byte[] file)
    {
        uint Id(byte[] data, long offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)offset));
        byte[] Sector(uint id) => file[(int)((id + 1) * 512)..(int)((id + 2) * 512)];
        var fatSectors = Enumerable.Range(0, 109).Select(i => Id(file, 76 + i * 4)).ToList();
        for (uint next = Id(file, 68); next < 0xFFFFFFFC;)
        {
            var sector = Sector(next);
            fatSectors.AddRange(Enumerable.Range(0, 127).Select(i => Id(sector, i * 4)));
            next = Id(sector, 508);
        }
        var fat = fatSectors.Where(s => s < 0xFFFFFFFC).SelectMany(s => Sector(s).Chunk(4)).Select(b => BitConverter.ToUInt32(b)).ToArray();
        byte[] Read(uint start)
        {
            var result = new MemoryStream();
            for (uint s = start; s < 0xFFFFFFFC; s = fat[s]) result.Write(Sector(s));
            return result.ToArray();
        }

        var directory = Read(Id(file, 48)).Chunk(128).Where(e => e[66] != 0).ToList();
        byte[] mini = Read(Id(directory[0], 116)), miniFat = Read(Id(file, 60));
        return directory.Where(e => e[66] == 2).ToDictionary(e => Encoding.Unicode.GetString(e, 0, BitConverter.ToUInt16(e, 64) - 2), e =>
        {
            uint start = Id(e, 116), size = Id(e, 120);
            if (size >= 4096) return Read(start)[..(int)size];
            var result = new MemoryStream();
            for (uint s = start; s < 0xFFFFFFFC; s = Id(miniFat, s * 4)) result.Write(mini, (int)s * 64, 64);
            return result.ToArray()[..(int)size];
        });
    }
}
