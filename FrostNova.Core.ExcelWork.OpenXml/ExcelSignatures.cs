using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FrostNova.Core.ExcelWork.Internal;
using FrostNova.Core.ExcelWork.Internal.Signing;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>How to sign a workbook.</summary>
    public sealed class SignatureOptions
    {
        /// <summary>Why the workbook is signed, up to 255 characters. Excel shows it with the signature.</summary>
        public string? Purpose { get; init; }

        /// <summary>The role or title of the signer.</summary>
        public string? Role { get; init; }

        /// <summary>The time of signing. The current time when null.</summary>
        public DateTimeOffset? Time { get; init; }

        /// <summary>SHA256, SHA384 or SHA512.</summary>
        public HashAlgorithmName HashAlgorithm { get; init; } = HashAlgorithmName.SHA256;

        /// <summary>Further certificates to store in the file, such as those between the signer's and the root.</summary>
        public IEnumerable<X509Certificate2>? Chain { get; init; }

        /// <summary>
        /// Sign on this signature line (<see cref="SignatureLine.Id"/>), so that the signature can be seen on the sheet and in
        /// print. Without it the signature is only listed in Excel's window.
        /// </summary>
        public Guid? Line { get; init; }

        /// <summary>What to write on the line, up to 100 characters. The name in the certificate when null.</summary>
        public string? Text { get; init; }

        /// <summary>A picture (PNG, JPEG, GIF or BMP) for the line instead of a text, such as a seal or a scanned signature.</summary>
        public byte[]? Image { get; init; }
    }

    /// <summary>A signature of a workbook.</summary>
    public sealed class ExcelSignature
    {
        internal ExcelSignature(X509Certificate2? certificate, IReadOnlyList<X509Certificate2> certificates, IReadOnlyList<string> problems, IReadOnlyList<string> uncovered)
        {
            (Certificate, Certificates, Problems, Uncovered) = (certificate, certificates, problems, uncovered);
        }

        /// <summary>
        /// Whether everything Excel shows is as it was signed. This says nothing about who signed: anyone can make a
        /// certificate with any name, so check that with <see cref="IsTrusted"/> or against a certificate you know.
        /// </summary>
        public bool IsValid => Problems.Count == 0;

        /// <summary>Why the signature is not valid.</summary>
        public IReadOnlyList<string> Problems { get; }

        /// <summary>
        /// Parts of the file that the signature does not speak of. Excel ignores them, such as data of other programs, and
        /// accepts the signature all the same.
        /// </summary>
        public IReadOnlyList<string> Uncovered { get; }

        /// <summary>The certificate of the signer.</summary>
        public X509Certificate2? Certificate { get; }

        /// <summary>All certificates stored with the signature.</summary>
        public IReadOnlyList<X509Certificate2> Certificates { get; }

        /// <summary>The name in the certificate.</summary>
        public string SignerName => Certificate?.GetNameInfo(X509NameType.SimpleName, false) ?? "";

        /// <summary>The time of signing, as the signer's computer had it.</summary>
        public DateTimeOffset? Time { get; internal init; }

        public string? Purpose { get; internal init; }

        public string? Role { get; internal init; }

        /// <summary>The name typed on a signature line.</summary>
        public string? Text { get; internal init; }

        /// <summary>The signature line that was signed, or null for a signature that is not visible on a sheet.</summary>
        public Guid? Line { get; internal init; }

        /// <summary>
        /// Whether the certificate leads to a root this computer trusts, is not expired and not revoked. The default asks
        /// the certificate authority online; pass a policy to decide otherwise.
        /// </summary>
        public bool IsTrusted(X509ChainPolicy? policy = null)
        {
            if (Certificate == null) return false;
            using var chain = new X509Chain();
            if (policy != null) chain.ChainPolicy = policy;
            chain.ChainPolicy.ExtraStore.AddRange(Certificates.ToArray());
            return chain.Build(Certificate);
        }
    }

    /// <summary>
    /// Digital signatures of saved workbooks (.xlsx, .xlsm …). They show who signed, and that nothing has changed since. Every
    /// change ends them, so sign last; saving a signed workbook with <see cref="ExcelOperator"/> removes its signatures.
    /// </summary>
    public static class ExcelSignatures
    {
        /// <summary>Sign a file. Signatures it has already stay valid, so several people can sign one after the other.</summary>
        /// <param name="certificate">A certificate with its private key (RSA or ECDSA).</param>
        /// <param name="password">The password of an encrypted file. It stays encrypted.</param>
        public static void Sign(string fileName, X509Certificate2 certificate, SignatureOptions? options = null, string password = "")
            => File.WriteAllBytes(fileName, Sign(File.ReadAllBytes(fileName), certificate, options, password));

        /// <summary>Sign a file in memory. The result is a new file.</summary>
        public static byte[] Sign(byte[] file, X509Certificate2 certificate, SignatureOptions? options = null, string password = "")
        {
            ArgumentNullException.ThrowIfNull(certificate);
            options ??= new SignatureOptions();
            if (options.Purpose?.Length > 255) throw new ArgumentException("The purpose can have up to 255 characters.", nameof(options));
            if (options.Text?.Length > 100) throw new ArgumentException("The text on the line can have up to 100 characters.", nameof(options));
            if (options.Line == null && (options.Text != null || options.Image != null)) throw new ArgumentException("A text or image needs a signature line to stand on. Set Line.", nameof(options));
            return Change(file, password, package => PackageSignature.Sign(package, certificate, options));
        }

        /// <summary>The signatures of a file, each checked against the content.</summary>
        public static IReadOnlyList<ExcelSignature> Read(string fileName, string password = "") => Read(File.ReadAllBytes(fileName), password);

        /// <summary>The signatures of a file in memory, each checked against the content.</summary>
        public static IReadOnlyList<ExcelSignature> Read(byte[] file, string password = "")
            => PackageSignature.Read(PackageEncryption.IsCompoundFile(file) ? PackageEncryption.Decrypt(file, password) : file);

        /// <summary>Remove all signatures of a file. The content stays as it is.</summary>
        public static void Remove(string fileName, string password = "") => File.WriteAllBytes(fileName, Remove(File.ReadAllBytes(fileName), password));

        /// <summary>Remove all signatures of a file in memory. The result is a new file.</summary>
        public static byte[] Remove(byte[] file, string password = "") => Change(file, password, PackageSignature.Remove);

        private static byte[] Change(byte[] file, string password, Func<byte[], byte[]> change)
            => PackageEncryption.IsCompoundFile(file) ? PackageEncryption.Encrypt(change(PackageEncryption.Decrypt(file, password)), password) : change(file);
    }
}
