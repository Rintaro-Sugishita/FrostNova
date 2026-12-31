using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>
    /// Encrypts a document with a password to open, using the scheme current Excel versions write themselves
    /// (MS-OFFCRYPTO "agile encryption": AES-256 with SHA-512).
    /// </summary>
    internal static partial class PackageEncryption
    {
        private const int SpinCount = 100000, SaltSize = 16, BlockSize = 16, KeySize = 32, HashSize = 64, SegmentSize = 4096;
        /// <summary>The longest password Excel lets a user enter.</summary>
        public const int MaxPasswordLength = 255;

        // Constants from the specification that make each derived key or initialization vector different.
        private static readonly byte[] VerifierInputKey = [0xFE, 0xA7, 0xD2, 0x76, 0x3B, 0x4B, 0x9E, 0x79];
        private static readonly byte[] VerifierHashKey = [0xD7, 0xAA, 0x0F, 0x6D, 0x30, 0x61, 0x34, 0x4E];
        private static readonly byte[] SecretKeyKey = [0x14, 0x6E, 0x0B, 0xE7, 0xAB, 0xAC, 0xD0, 0xD6];
        private static readonly byte[] HmacKeyKey = [0x5F, 0xB2, 0xAD, 0x01, 0x0C, 0xB9, 0xE1, 0xF6];
        private static readonly byte[] HmacValueKey = [0xA0, 0x67, 0x7F, 0x02, 0xB2, 0x2C, 0x84, 0x33];

        /// <summary>True when the content is a compound file: an encrypted document or the old .xls format.</summary>
        public static bool IsCompoundFile(ReadOnlySpan<byte> content) => content.StartsWith(CompoundFile.Signature);

        public static byte[] Encrypt(byte[] package, string password)
        {
            byte[] secretKey = RandomNumberGenerator.GetBytes(KeySize), dataSalt = RandomNumberGenerator.GetBytes(SaltSize);

            // The document is encrypted in segments, each with its own initialization vector.
            using var aes = Aes.Create();
            aes.Key = secretKey;
            var encrypted = new byte[8 + (package.Length + BlockSize - 1) / BlockSize * BlockSize];
            BinaryPrimitives.WriteInt64LittleEndian(encrypted, package.Length);
            var number = new byte[4];
            for (int start = 0, segment = 0; start < package.Length; start += SegmentSize, segment++)
            {
                int length = Math.Min(SegmentSize, package.Length - start);
                var plain = new byte[(length + BlockSize - 1) / BlockSize * BlockSize];
                package.AsSpan(start, length).CopyTo(plain);
                BinaryPrimitives.WriteInt32LittleEndian(number, segment);
                aes.EncryptCbc(plain, Vector(dataSalt, number), encrypted.AsSpan(8 + start), PaddingMode.None);
            }

            // Lets the reader detect a changed file.
            var hmacKey = RandomNumberGenerator.GetBytes(HashSize);
            var encryptedHmacKey = aes.EncryptCbc(hmacKey, Vector(dataSalt, HmacKeyKey), PaddingMode.None);
            var encryptedHmacValue = aes.EncryptCbc(HMACSHA512.HashData(hmacKey, encrypted), Vector(dataSalt, HmacValueKey), PaddingMode.None);

            // The password protects the secret key, and a random value with its hash to check the password against.
            byte[] passwordSalt = RandomNumberGenerator.GetBytes(SaltSize), verifier = RandomNumberGenerator.GetBytes(SaltSize);
            var passwordHash = HashPassword(password, passwordSalt);
            string Protect(byte[] value, byte[] blockKey)
            {
                using var keyAes = Aes.Create();
                keyAes.Key = SHA512.HashData([.. passwordHash, .. blockKey])[..KeySize];
                return Convert.ToBase64String(keyAes.EncryptCbc(value, passwordSalt, PaddingMode.None));
            }

            string common = $"saltSize=\"{SaltSize}\" blockSize=\"{BlockSize}\" keyBits=\"{KeySize * 8}\" hashSize=\"{HashSize}\" cipherAlgorithm=\"AES\" cipherChaining=\"ChainingModeCBC\" hashAlgorithm=\"SHA512\"";
            string xml = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n"
                + "<encryption xmlns=\"http://schemas.microsoft.com/office/2006/encryption\" xmlns:p=\"http://schemas.microsoft.com/office/2006/keyEncryptor/password\">"
                + $"<keyData {common} saltValue=\"{Convert.ToBase64String(dataSalt)}\"/>"
                + $"<dataIntegrity encryptedHmacKey=\"{Convert.ToBase64String(encryptedHmacKey)}\" encryptedHmacValue=\"{Convert.ToBase64String(encryptedHmacValue)}\"/>"
                + "<keyEncryptors><keyEncryptor uri=\"http://schemas.microsoft.com/office/2006/keyEncryptor/password\">"
                + $"<p:encryptedKey spinCount=\"{SpinCount}\" {common} saltValue=\"{Convert.ToBase64String(passwordSalt)}\""
                + $" encryptedVerifierHashInput=\"{Protect(verifier, VerifierInputKey)}\" encryptedVerifierHashValue=\"{Protect(SHA512.HashData(verifier), VerifierHashKey)}\""
                + $" encryptedKeyValue=\"{Protect(secretKey, SecretKeyKey)}\"/>"
                + "</keyEncryptor></keyEncryptors></encryption>";
            // Version 4.4 with the flag for agile encryption, followed by the description.
            byte[] info = [4, 0, 4, 0, 0x40, 0, 0, 0, .. Encoding.UTF8.GetBytes(xml)];

            return CompoundFile.Write(new CompoundFile.Entry("EncryptedPackage", encrypted), new CompoundFile.Entry("EncryptionInfo", info), DataSpaces());
        }

        private static byte[] Vector(byte[] salt, byte[] blockKey) => SHA512.HashData([.. salt, .. blockKey])[..BlockSize];

        /// <summary>Hash the password many times over, which makes guessing slow.</summary>
        private static byte[] HashPassword(string password, byte[] salt)
        {
            var hash = SHA512.HashData([.. salt, .. Encoding.Unicode.GetBytes(password)]);
            var input = new byte[4 + HashSize];
            for (int i = 0; i < SpinCount; i++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(input, i);
                hash.CopyTo(input, 4);
                SHA512.HashData(input, hash);
            }
            return hash;
        }

        /// <summary>The fixed description of how the encrypted stream is to be transformed.</summary>
        private static CompoundFile.Entry DataSpaces()
        {
            const string space = "StrongEncryptionDataSpace", transform = "StrongEncryptionTransform";
            static byte[] Int(int value) => BitConverter.IsLittleEndian ? BitConverter.GetBytes(value) : BitConverter.GetBytes(BinaryPrimitives.ReverseEndianness(value));
            static byte[] Text(string value)
            {
                var bytes = Encoding.Unicode.GetBytes(value);
                return [.. Int(bytes.Length), .. bytes, .. new byte[(4 - bytes.Length % 4) % 4]];
            }
            byte[] versions = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0]; // reader, updater and writer 1.0

            byte[] mapEntry = [.. Int(1), .. Int(0), .. Text("EncryptedPackage"), .. Text(space)];
            byte[] transformId = [.. Int(1), .. Text("{FF9A3F03-56EF-4613-BDD5-5A41C1D07246}")];
            byte[] primary = [.. Int(transformId.Length + 4), .. transformId, .. Text("Microsoft.Container.EncryptionTransform"), .. versions, .. Int(0), .. Int(0), .. Int(0), .. Int(4)];
            return new CompoundFile.Entry("\u0006DataSpaces", null,
                new CompoundFile.Entry("Version", [.. Text("Microsoft.Container.DataSpaces"), .. versions]),
                new CompoundFile.Entry("DataSpaceMap", [.. Int(8), .. Int(1), .. Int(mapEntry.Length + 4), .. mapEntry]),
                new CompoundFile.Entry("DataSpaceInfo", null, new CompoundFile.Entry(space, [.. Int(8), .. Int(1), .. Text(transform)])),
                new CompoundFile.Entry("TransformInfo", null, new CompoundFile.Entry(transform, null, new CompoundFile.Entry("\u0006Primary", primary))));
        }
    }
}
