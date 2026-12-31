using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FrostNova.Core.ExcelWork.Internal.Signing
{
    /// <summary>The names XML signatures use for algorithms.</summary>
    internal static class SignatureAlgorithms
    {
        private const string Base = "http://www.w3.org/2000/09/xmldsig#", Encryption = "http://www.w3.org/2001/04/xmlenc#", More = "http://www.w3.org/2001/04/xmldsig-more#";

        public static string NameOf(HashAlgorithmName hash) => hash.Name switch
        {
            "SHA256" => Encryption + "sha256",
            "SHA384" => More + "sha384",
            "SHA512" => Encryption + "sha512",
            _ => throw new NotSupportedException($"Signatures with {hash.Name} are not supported. Use SHA256, SHA384 or SHA512."),
        };

        public static byte[] Hash(string? algorithm, byte[] content) => algorithm switch
        {
            // Files of Office 2007 still have it.
            Base + "sha1" => SHA1.HashData(content),
            Encryption + "sha256" => SHA256.HashData(content),
            More + "sha384" => SHA384.HashData(content),
            Encryption + "sha512" => SHA512.HashData(content),
            _ => throw new NotSupportedException($"The algorithm '{algorithm}' is not supported."),
        };

        public static (string algorithm, byte[] value) Sign(X509Certificate2 certificate, HashAlgorithmName hash, Func<string, byte[]> content)
        {
            var suffix = hash.Name!.ToLowerInvariant();
            if (certificate.GetRSAPrivateKey() is { } rsa)
            {
                using (rsa) return (More + "rsa-" + suffix, rsa.SignData(content(More + "rsa-" + suffix), hash, RSASignaturePadding.Pkcs1));
            }
            if (certificate.GetECDsaPrivateKey() is { } curve)
            {
                using (curve) return (More + "ecdsa-" + suffix, curve.SignData(content(More + "ecdsa-" + suffix), hash));
            }
            throw new ArgumentException(certificate.HasPrivateKey ? "Only certificates with an RSA or ECDSA key can sign." : "The certificate has no private key, which is needed to sign.", nameof(certificate));
        }

        public static bool Verify(X509Certificate2 certificate, string? algorithm, byte[] content, byte[] signature)
        {
            var (isRsa, hash) = algorithm switch
            {
                Base + "rsa-sha1" => (true, HashAlgorithmName.SHA1),
                More + "rsa-sha256" => (true, HashAlgorithmName.SHA256),
                More + "rsa-sha384" => (true, HashAlgorithmName.SHA384),
                More + "rsa-sha512" => (true, HashAlgorithmName.SHA512),
                More + "ecdsa-sha256" => (false, HashAlgorithmName.SHA256),
                More + "ecdsa-sha384" => (false, HashAlgorithmName.SHA384),
                More + "ecdsa-sha512" => (false, HashAlgorithmName.SHA512),
                _ => throw new NotSupportedException($"The algorithm '{algorithm}' is not supported."),
            };
            if (isRsa)
            {
                using var rsa = certificate.GetRSAPublicKey();
                return rsa?.VerifyData(content, signature, hash, RSASignaturePadding.Pkcs1) == true;
            }
            using var curve = certificate.GetECDsaPublicKey();
            return curve?.VerifyData(content, signature, hash) == true;
        }
    }
}
