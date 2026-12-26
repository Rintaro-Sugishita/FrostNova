using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>Reads files with a password to open: the "agile" encryption of Excel 2010 and later and the "standard" one of Excel 2007.</summary>
    internal static partial class PackageEncryption
    {
        public static byte[] Decrypt(byte[] file, string password)
        {
            var streams = CompoundFile.Read(file);
            if (!streams.TryGetValue("EncryptionInfo", out var info) || !streams.TryGetValue("EncryptedPackage", out var package) || info.Length < 8)
            {
                throw new NotSupportedException("The old .xls format cannot be opened.");
            }
            int major = BinaryPrimitives.ReadUInt16LittleEndian(info), minor = BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(2));
            var result = (major, minor) switch
            {
                (4, 4) => DecryptAgile(info, package, password),
                (2 or 3 or 4, 2) => DecryptStandard(info, package, password),
                _ => throw new NotSupportedException("The file is protected in a way that is not supported, such as rights management or a certificate."),
            };
            return result ?? throw new ExcelPasswordException(password.Length == 0 ? "The file is protected with a password. Pass it to Open." : "The password is not correct.");
        }

        /// <summary>Every algorithm the description may name.</summary>
        private static byte[] Hash(string name, ReadOnlySpan<byte> data) => name switch
        {
            "SHA512" => SHA512.HashData(data),
            "SHA384" => SHA384.HashData(data),
            "SHA256" => SHA256.HashData(data),
            "SHA1" or "SHA-1" => SHA1.HashData(data),
            _ => throw new NotSupportedException($"The file is encrypted with {name}, which is not supported."),
        };

        /// <summary>Cut or fill up a hash to the length a key needs.</summary>
        private static byte[] Resize(byte[] value, int length)
        {
            var result = new byte[length];
            result.AsSpan().Fill(0x36);
            value.AsSpan(0, Math.Min(length, value.Length)).CopyTo(result);
            return result;
        }

        private static byte[]? DecryptAgile(byte[] info, byte[] package, string password)
        {
            var root = XDocument.Parse(Encoding.UTF8.GetString(info, 8, info.Length - 8).TrimEnd('\0')).Root!;
            XNamespace ns = root.Name.Namespace, p = "http://schemas.microsoft.com/office/2006/keyEncryptor/password";
            var data = root.Element(ns + "keyData")!;
            var key = root.Descendants(p + "encryptedKey").FirstOrDefault()
                ?? throw new NotSupportedException("The file is protected with a certificate, not with a password.");
            static int Number(XElement e, string name) => (int)e.Attribute(name)!;
            static byte[] Bytes(XElement e, string name) => Convert.FromBase64String((string)e.Attribute(name)!);
            static void Check(XElement e)
            {
                if ((string?)e.Attribute("cipherAlgorithm") != "AES" || (string?)e.Attribute("cipherChaining") != "ChainingModeCBC") throw new NotSupportedException("The cipher of the file is not supported.");
            }
            Check(data);
            Check(key);

            string hash = (string)key.Attribute("hashAlgorithm")!;
            var salt = Bytes(key, "saltValue");
            var passwordHash = SpinHash(hash, salt, password, Number(key, "spinCount"));
            byte[] Open(string name, byte[] blockKey)
            {
                using var aes = Aes.Create();
                aes.Key = Resize(Hash(hash, [.. passwordHash, .. blockKey]), Number(key, "keyBits") / 8);
                return aes.DecryptCbc(Bytes(key, name), Resize(salt, Number(key, "blockSize")), PaddingMode.None);
            }
            var verifier = Open("encryptedVerifierHashInput", VerifierInputKey)[..Number(key, "saltSize")];
            int size = Number(key, "hashSize");
            if (!CryptographicOperations.FixedTimeEquals(Hash(hash, verifier).AsSpan(0, size), Open("encryptedVerifierHashValue", VerifierHashKey).AsSpan(0, size))) return null;

            string dataHash = (string)data.Attribute("hashAlgorithm")!;
            var dataSalt = Bytes(data, "saltValue");
            int block = Number(data, "blockSize");
            byte[] VectorOf(byte[] blockKey) => Resize(Hash(dataHash, [.. dataSalt, .. blockKey]), block);
            using var cipher = Aes.Create();
            cipher.Key = Open("encryptedKeyValue", SecretKeyKey)[..(Number(data, "keyBits") / 8)];

            if (root.Element(ns + "dataIntegrity") is { } integrity && dataHash == "SHA512")
            {
                var hmacKey = cipher.DecryptCbc(Bytes(integrity, "encryptedHmacKey"), VectorOf(HmacKeyKey), PaddingMode.None);
                var expected = cipher.DecryptCbc(Bytes(integrity, "encryptedHmacValue"), VectorOf(HmacValueKey), PaddingMode.None);
                if (!CryptographicOperations.FixedTimeEquals(HMACSHA512.HashData(hmacKey.AsSpan(0, HashSize), package), expected.AsSpan(0, HashSize)))
                    throw new InvalidDataException("The encrypted file is damaged.");
            }

            var result = new byte[BinaryPrimitives.ReadInt64LittleEndian(package)];
            var number = new byte[4];
            for (int start = 0, segment = 0; start < result.Length; start += SegmentSize, segment++)
            {
                int length = Math.Min(SegmentSize, (package.Length - 8 - start) / block * block);
                BinaryPrimitives.WriteInt32LittleEndian(number, segment);
                var plain = cipher.DecryptCbc(package.AsSpan(8 + start, length), VectorOf(number), PaddingMode.None);
                plain.AsSpan(0, Math.Min(plain.Length, result.Length - start)).CopyTo(result.AsSpan(start));
            }
            return result;
        }

        private static byte[] SpinHash(string name, byte[] salt, string password, int spins)
        {
            var hash = Hash(name, [.. salt, .. Encoding.Unicode.GetBytes(password)]);
            var input = new byte[4 + hash.Length];
            for (int i = 0; i < spins; i++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(input, i);
                hash.CopyTo(input, 4);
                hash = Hash(name, input);
            }
            return hash;
        }

        private static byte[]? DecryptStandard(byte[] info, byte[] package, string password)
        {
            int headerSize = BinaryPrimitives.ReadInt32LittleEndian(info.AsSpan(8));
            var header = info.AsSpan(12, headerSize);
            int algorithm = BinaryPrimitives.ReadInt32LittleEndian(header[8..]), keyBytes = BinaryPrimitives.ReadInt32LittleEndian(header[16..]) / 8;
            if (algorithm is not (0x660E or 0x660F or 0x6610)) throw new NotSupportedException("The cipher of the file is not supported.");
            var verifier = info.AsSpan(12 + headerSize);
            int saltSize = BinaryPrimitives.ReadInt32LittleEndian(verifier);
            var salt = verifier.Slice(4, saltSize).ToArray();
            var encryptedVerifier = verifier.Slice(4 + saltSize, 16);
            var encryptedHash = verifier.Slice(4 + saltSize + 16 + 4, 32);

            var hash = SHA1.HashData([.. SpinHash("SHA1", salt, password, 50000), 0, 0, 0, 0]);
            byte[] Derive(byte fill)
            {
                var buffer = new byte[64];
                buffer.AsSpan().Fill(fill);
                for (int i = 0; i < hash.Length; i++) buffer[i] ^= hash[i];
                return SHA1.HashData(buffer);
            }
            using var aes = Aes.Create();
            aes.Key = ((byte[])[.. Derive(0x36), .. Derive(0x5C)])[..keyBytes];
            var plain = aes.DecryptEcb(encryptedVerifier, PaddingMode.None);
            if (!CryptographicOperations.FixedTimeEquals(SHA1.HashData(plain), aes.DecryptEcb(encryptedHash, PaddingMode.None).AsSpan(0, 20))) return null;
            long length = BinaryPrimitives.ReadInt64LittleEndian(package);
            return aes.DecryptEcb(package.AsSpan(8, (package.Length - 8) / 16 * 16), PaddingMode.None)[..(int)length];
        }
    }
}
