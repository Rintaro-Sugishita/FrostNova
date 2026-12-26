using System.Globalization;
using System.IO.Packaging;
using System.Numerics;
using System.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml;

namespace FrostNova.Core.ExcelWork.Internal.Signing
{
    /// <summary>
    /// Signatures of a workbook as specified for packages (ECMA-376 part 2) with the additions of Office (MS-OFFCRYPTO 2.5.2).
    /// </summary>
    internal static class PackageSignature
    {
        public const string OriginRelation = "http://schemas.openxmlformats.org/package/2006/relationships/digital-signature/origin";
        private const string SignatureRelation = "http://schemas.openxmlformats.org/package/2006/relationships/digital-signature/signature";
        private const string ContentTypes = "application/vnd.openxmlformats-package.", RelationshipsType = ContentTypes + "relationships+xml";
        private const string OriginType = ContentTypes + "digital-signature-origin", SignatureType = ContentTypes + "digital-signature-xmlsignature+xml";
        private const string Dsig = "http://www.w3.org/2000/09/xmldsig#", Package2006 = "http://schemas.openxmlformats.org/package/2006/digital-signature", Office = "http://schemas.microsoft.com/office/2006/digsig", Etsi = "http://uri.etsi.org/01903/v1.3.2#";
        private const string Relationships = "http://schemas.openxmlformats.org/package/2006/relationships", RelationshipTransform = "http://schemas.openxmlformats.org/package/2006/RelationshipTransform";
        private const string TimeFormat = "yyyy-MM-ddTHH:mm:ssZ";

        public static bool IsPart(string contentType) => contentType is OriginType or SignatureType || contentType == ContentTypes + "digital-signature-certificate";

        /// <summary>What signatures leave out, because it is not content: the properties of the file, its preview and the signatures themselves.</summary>
        private static bool IsLeftOut(PackageRelationship relationship) => IsLeftOut(relationship.RelationshipType);

        private static bool IsLeftOut(string type) => type == OriginRelation || type.EndsWith("/metadata/core-properties", StringComparison.Ordinal) || type.EndsWith("/metadata/thumbnail", StringComparison.Ordinal)
            || type.EndsWith("/extended-properties", StringComparison.Ordinal) || type.EndsWith("/extendedProperties", StringComparison.Ordinal) || type.EndsWith("/custom-properties", StringComparison.Ordinal) || type.EndsWith("/customProperties", StringComparison.Ordinal);

        private static byte[] Read(PackagePart part)
        {
            using var stream = part.GetStream(FileMode.Open, FileAccess.Read);
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }

        /// <summary>The parts and relationships that make up the content.</summary>
        private static (List<PackagePart> parts, List<(PackagePart part, List<string> ids)> relationships) ContentOf(Package package)
        {
            var parts = new List<PackagePart>();
            var relationships = new List<(PackagePart, List<string>)>();
            var skipped = package.GetRelationships().Where(r => IsLeftOut(r) && r.TargetMode == TargetMode.Internal).Select(r => PackUriHelper.ResolvePartUri(new Uri("/", UriKind.Relative), r.TargetUri)).ToHashSet();
            foreach (var part in package.GetParts().OrderBy(p => p.Uri.ToString(), StringComparer.Ordinal))
            {
                if (part.ContentType != RelationshipsType)
                {
                    if (!skipped.Contains(part.Uri) && !IsPart(part.ContentType)) parts.Add(part);
                    continue;
                }
                var source = PackUriHelper.GetSourcePartUriFromRelationshipPartUri(part.Uri);
                bool isRoot = source.OriginalString == "/";
                if (!isRoot && (!package.PartExists(source) || skipped.Contains(source) || IsPart(package.GetPart(source).ContentType))) continue;
                var ids = Entries(Read(part)).Where(e => !(isRoot && IsLeftOut(e.GetAttribute("Type")))).Select(e => e.GetAttribute("Id")).ToList();
                if (ids.Count > 0) relationships.Add((part, ids));
            }
            return (parts, relationships);
        }

        private static IEnumerable<XmlElement> Entries(byte[] relationships)
            => Canonical.Load(relationships).DocumentElement!.ChildNodes.OfType<XmlElement>().Where(e => e.LocalName == "Relationship" && e.NamespaceURI == Relationships);

        /// <summary>The chosen relationships in the order and form that is signed.</summary>
        private static byte[] Transform(byte[] relationships, Func<XmlElement, bool> isChosen)
        {
            var text = new StringBuilder($"<Relationships xmlns=\"{Relationships}\">");
            foreach (var entry in Entries(relationships).Where(isChosen).OrderBy(e => e.GetAttribute("Id"), StringComparer.Ordinal))
            {
                var mode = entry.GetAttribute("TargetMode");
                text.Append($"<Relationship Id=\"{Escape(entry.GetAttribute("Id"))}\" Target=\"{Escape(entry.GetAttribute("Target"))}\" TargetMode=\"{(mode.Length == 0 ? "Internal" : mode)}\" Type=\"{Escape(entry.GetAttribute("Type"))}\"/>");
            }
            return Canonical.Write(Canonical.Load(Encoding.UTF8.GetBytes(text.Append("</Relationships>").ToString())));
        }

        private static string Escape(string text) => SecurityElement.Escape(text)!.Replace("\t", "&#x9;").Replace("\n", "&#xA;").Replace("\r", "&#xD;");

        #region sign

        public static byte[] Sign(byte[] file, X509Certificate2 certificate, SignatureOptions options)
        {
            using var stream = new MemoryStream();
            stream.Write(file);
            using (var package = Package.Open(stream, FileMode.Open, FileAccess.ReadWrite))
            {
                var origin = package.GetRelationshipsByType(OriginRelation).Select(r => PackUriHelper.ResolvePartUri(new Uri("/", UriKind.Relative), r.TargetUri)).FirstOrDefault(package.PartExists);
                if (origin == null)
                {
                    origin = new Uri("/_xmlsignatures/origin.sigs", UriKind.Relative);
                    package.CreatePart(origin, OriginType);
                    package.CreateRelationship(origin, TargetMode.Internal, OriginRelation);
                }
                // Until then the relationships are only in memory.
                package.Flush();
                var signature = Encoding.UTF8.GetBytes(Compose(package, certificate, options));
                int number = 1;
                while (package.PartExists(new Uri($"/_xmlsignatures/sig{number}.xml", UriKind.Relative))) number++;
                var part = package.CreatePart(new Uri($"/_xmlsignatures/sig{number}.xml", UriKind.Relative), SignatureType, CompressionOption.Normal);
                using (var target = part.GetStream(FileMode.Create, FileAccess.Write)) target.Write(signature);
                package.GetPart(origin).CreateRelationship(part.Uri, TargetMode.Internal, SignatureRelation);
            }
            return stream.ToArray();
        }

        private static string Compose(Package package, X509Certificate2 certificate, SignatureOptions options)
        {
            var hash = options.HashAlgorithm;
            string digest = SignatureAlgorithms.NameOf(hash);
            string Digest(byte[] content) => $"<DigestMethod Algorithm=\"{digest}\"/><DigestValue>{Convert.ToBase64String(SignatureAlgorithms.Hash(digest, content))}</DigestValue>";
            var now = options.Time ?? DateTimeOffset.UtcNow;
            string time = now.ToUniversalTime().ToString(TimeFormat, CultureInfo.InvariantCulture);

            var manifest = new StringBuilder();
            var (parts, relationships) = ContentOf(package);
            foreach (var (part, ids) in relationships)
            {
                manifest.Append($"<Reference URI=\"{Escape(part.Uri + "?ContentType=" + part.ContentType)}\"><Transforms><Transform Algorithm=\"{RelationshipTransform}\">");
                foreach (var own in ids.Order(StringComparer.Ordinal)) manifest.Append($"<mdssi:RelationshipReference xmlns:mdssi=\"{Package2006}\" SourceId=\"{Escape(own)}\"/>");
                manifest.Append($"</Transform><Transform Algorithm=\"{Canonical.Inclusive}\"/></Transforms>{Digest(Transform(Read(part), e => ids.Contains(e.GetAttribute("Id"))))}</Reference>");
            }
            foreach (var part in parts) manifest.Append($"<Reference URI=\"{Escape(part.Uri + "?ContentType=" + part.ContentType)}\">{Digest(Read(part))}</Reference>");

            bool isLine = options.Line != null;
            string name = certificate.GetNameInfo(X509NameType.SimpleName, false), text = !isLine || options.Image != null ? "" : options.Text ?? (name.Length > 100 ? name[..100] : name);
            var images = new List<(string id, byte[] content)>();
            if (options.Line is { } id)
            {
                var (line, width, height) = SignatureLineStore.Find(package, id) ?? throw new ArgumentException("The file has no such signature line.", nameof(options));
                if (Read(package).Any(s => s.Line == id)) throw new InvalidOperationException("The signature line is signed already.");
                var content = new SignatureLinePainter.Content(line, name, text, options.Image, now);
                images.Add(("idValidSigLnImg", SignatureLinePainter.ToPng(content, width, height)));
                images.Add(("idInvalidSigLnImg", SignatureLinePainter.ToPng(content with { IsInvalid = true }, width, height)));
            }
            var version = Environment.OSVersion.Version;
            var info = $"<SetupID>{(isLine ? options.Line!.Value.ToString("B").ToUpperInvariant() : "")}</SetupID><SignatureText>{Escape(text)}</SignatureText><SignatureImage>{(options.Image == null ? "" : Convert.ToBase64String(options.Image))}</SignatureImage>"
                + $"<SignatureComments>{Escape(options.Purpose ?? "")}</SignatureComments><WindowsVersion>{(OperatingSystem.IsWindows() ? $"{version.Major}.{version.Minor}" : "10.0")}</WindowsVersion><OfficeVersion>16.0</OfficeVersion><ApplicationVersion>16.0</ApplicationVersion>"
                + "<Monitors>1</Monitors><HorizontalResolution>1920</HorizontalResolution><VerticalResolution>1080</VerticalResolution><ColorDepth>32</ColorDepth>"
                + $"<SignatureProviderId>{Guid.Empty:B}</SignatureProviderId><SignatureProviderUrl></SignatureProviderUrl><SignatureProviderDetails>9</SignatureProviderDetails><SignatureType>{(isLine ? 2 : 1)}</SignatureType>";
            var role = string.IsNullOrEmpty(options.Role) ? "" : $"<xd:SignerRole><xd:ClaimedRoles><xd:ClaimedRole>{Escape(options.Role)}</xd:ClaimedRole></xd:ClaimedRoles></xd:SignerRole>";
            var number = new BigInteger(certificate.SerialNumberBytes.Span, isUnsigned: false, isBigEndian: true);

            var objects = new List<string>
            {
                $"<Object Id=\"idPackageObject\"><Manifest>{manifest}</Manifest><SignatureProperties><SignatureProperty Id=\"idSignatureTime\" Target=\"#idPackageSignature\"><mdssi:SignatureTime xmlns:mdssi=\"{Package2006}\"><mdssi:Format>YYYY-MM-DDThh:mm:ssTZD</mdssi:Format><mdssi:Value>{time}</mdssi:Value></mdssi:SignatureTime></SignatureProperty></SignatureProperties></Object>",
                $"<Object Id=\"idOfficeObject\"><SignatureProperties><SignatureProperty Id=\"idOfficeV1Details\" Target=\"#idPackageSignature\"><SignatureInfoV1 xmlns=\"{Office}\">{info}</SignatureInfoV1></SignatureProperty></SignatureProperties></Object>",
            };
            var references = new List<(string uri, string type)> { ("idPackageObject", Dsig + "Object"), ("idOfficeObject", Dsig + "Object"), ("idSignedProperties", "http://uri.etsi.org/01903#SignedProperties") };
            foreach (var (target, image) in images)
            {
                objects.Add($"<Object Id=\"{target}\">{Convert.ToBase64String(image)}</Object>");
                references.Add((target, Dsig + "Object"));
            }
            objects.Add($"<Object><xd:QualifyingProperties xmlns:xd=\"{Etsi}\" Target=\"#idPackageSignature\"><xd:SignedProperties Id=\"idSignedProperties\"><xd:SignedSignatureProperties><xd:SigningTime>{time}</xd:SigningTime>"
                + $"<xd:SigningCertificate><xd:Cert><xd:CertDigest>{Digest(certificate.RawData)}</xd:CertDigest><xd:IssuerSerial><X509IssuerName>{Escape(certificate.Issuer)}</X509IssuerName><X509SerialNumber>{number}</X509SerialNumber></xd:IssuerSerial></xd:Cert></xd:SigningCertificate>"
                + $"<xd:SignaturePolicyIdentifier><xd:SignaturePolicyImplied/></xd:SignaturePolicyIdentifier>{role}</xd:SignedSignatureProperties></xd:SignedProperties></xd:QualifyingProperties></Object>");

            var chain = string.Concat(new[] { certificate }.Concat(options.Chain ?? []).DistinctBy(c => c.Thumbprint).Select(c => $"<X509Certificate>{Convert.ToBase64String(c.RawData)}</X509Certificate>"));
            string Whole(string signed, string value) => $"<Signature xmlns=\"{Dsig}\" Id=\"idPackageSignature\">{signed}<SignatureValue>{value}</SignatureValue><KeyInfo><X509Data>{chain}</X509Data></KeyInfo>{string.Concat(objects)}</Signature>";

            // The parts of the signature are signed as they are read back, including the namespaces around them.
            var draft = Canonical.Load(Encoding.UTF8.GetBytes(Whole("", ""))).DocumentElement!;
            var hashes = string.Concat(references.Select(r => $"<Reference Type=\"{r.type}\" URI=\"#{r.uri}\">{(r.uri == "idSignedProperties" ? $"<Transforms><Transform Algorithm=\"{Canonical.Inclusive}\"/></Transforms>" : "")}{Digest(Canonical.Write(ById(draft, r.uri)!))}</Reference>"));
            string signed = "";
            var (_, value) = SignatureAlgorithms.Sign(certificate, hash, algorithm =>
            {
                signed = $"<SignedInfo><CanonicalizationMethod Algorithm=\"{Canonical.Inclusive}\"/><SignatureMethod Algorithm=\"{algorithm}\"/>{hashes}</SignedInfo>";
                return Canonical.Write(Child(Canonical.Load(Encoding.UTF8.GetBytes(Whole(signed, ""))).DocumentElement!, "SignedInfo")!);
            });
            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + Whole(signed, Convert.ToBase64String(value));
        }

        #endregion

        #region read

        private static XmlElement? Child(XmlNode? parent, string name) => parent?.ChildNodes.OfType<XmlElement>().FirstOrDefault(e => e.LocalName == name);

        private static IEnumerable<XmlElement> Children(XmlNode? parent, string name) => parent?.ChildNodes.OfType<XmlElement>().Where(e => e.LocalName == name) ?? [];

        private static IEnumerable<XmlElement> Below(XmlNode? node) => node?.ChildNodes.OfType<XmlElement>().SelectMany(e => Below(e).Prepend(e)) ?? [];

        private static XmlElement? ById(XmlElement signature, string id)
        {
            // An id that occurs twice could make a reader look at something else than what was signed.
            var found = Below(signature).Where(e => e.GetAttribute("Id") == id || e.GetAttribute("id") == id || e.GetAttribute("ID") == id).ToList();
            return found.Count == 1 ? found[0] : null;
        }

        public static List<ExcelSignature> Read(byte[] file)
        {
            using var package = Package.Open(new MemoryStream(file), FileMode.Open, FileAccess.Read);
            return Read(package);
        }

        private static List<ExcelSignature> Read(Package package)
        {
            var result = new List<ExcelSignature>();
            foreach (var origin in package.GetRelationshipsByType(OriginRelation))
            {
                var uri = PackUriHelper.ResolvePartUri(new Uri("/", UriKind.Relative), origin.TargetUri);
                if (!package.PartExists(uri)) continue;
                foreach (var relation in package.GetPart(uri).GetRelationshipsByType(SignatureRelation))
                {
                    var target = PackUriHelper.ResolvePartUri(uri, relation.TargetUri);
                    if (package.PartExists(target)) result.Add(Read(package, package.GetPart(target)));
                }
            }
            return result;
        }

        private static ExcelSignature Read(Package package, PackagePart part)
        {
            var problems = new List<string>();
            var uncovered = new List<string>();
            X509Certificate2? signer = null;
            var others = new List<X509Certificate2>();
            var signedElements = new List<XmlElement>();
            XmlElement? signature = null;
            try
            {
                signature = Canonical.Load(Read(part)).DocumentElement!;
                if (signature.LocalName != "Signature" || signature.NamespaceURI != Dsig) throw new FormatException("The signature cannot be read.");
                others = Children(Child(signature, "KeyInfo"), "X509Data").SelectMany(d => Children(d, "X509Certificate")).Select(c => Certificate(Convert.FromBase64String(c.InnerText))).ToList();
                // Some programs keep the certificate in a part of its own.
                foreach (var relation in part.GetRelationshipsByType("http://schemas.openxmlformats.org/package/2006/relationships/digital-signature/certificate"))
                {
                    if (PackUriHelper.ResolvePartUri(part.Uri, relation.TargetUri) is var uri && package.PartExists(uri)) others.Add(Certificate(Read(package.GetPart(uri))));
                }
                var info = Child(signature, "SignedInfo") ?? throw new FormatException("The signature cannot be read.");
                var form = Child(info, "CanonicalizationMethod")?.GetAttribute("Algorithm");
                if (!Canonical.Knows(form)) throw new NotSupportedException($"The algorithm '{form}' is not supported.");
                var content = Canonical.Write(info, form!, KeptPrefixes(Child(info, "CanonicalizationMethod")));
                var value = Convert.FromBase64String(Child(signature, "SignatureValue")?.InnerText ?? "");
                signer = others.FirstOrDefault(c => SignatureAlgorithms.Verify(c, Child(info, "SignatureMethod")?.GetAttribute("Algorithm"), content, value));
                if (signer == null) problems.Add(others.Count == 0 ? "The signature has no certificate." : "The signature does not match its certificate.");
                foreach (var reference in Children(info, "Reference")) Check(package, signature, reference, problems, signedElements);

                var covered = new Dictionary<string, HashSet<string>?>(StringComparer.OrdinalIgnoreCase);
                foreach (var manifest in signedElements.ToList().SelectMany(e => Below(e).Prepend(e)).Where(e => e.LocalName == "Manifest" && e.NamespaceURI == Dsig).Distinct().ToList())
                {
                    foreach (var reference in Children(manifest, "Reference")) Check(package, signature, reference, problems, signedElements, covered);
                }
                CheckCoverage(package, covered, problems, uncovered);

                if (signer != null && Signed("SigningCertificate", Etsi) is { } own && Child(Child(own, "Cert"), "CertDigest") is { } expected
                    && !SignatureAlgorithms.Hash(Child(expected, "DigestMethod")?.GetAttribute("Algorithm"), signer.RawData).AsSpan().SequenceEqual(Convert.FromBase64String(Child(expected, "DigestValue")?.InnerText ?? "")))
                {
                    problems.Add("The signature was made with another certificate.");
                }
            }
            catch (Exception e) when (e is FormatException or NotSupportedException or XmlException or System.Security.Cryptography.CryptographicException or ArgumentException or UriFormatException)
            {
                problems.Add(e.Message);
            }

            // Only what is signed counts.
            XmlElement? Signed(string name, string space) => signedElements.SelectMany(e => Below(e).Prepend(e)).FirstOrDefault(e => e.LocalName == name && e.NamespaceURI == space);
            string? Detail(string name) => Signed("SignatureInfoV1", Office) is { } details && Child(details, name)?.InnerText is { Length: > 0 } text ? text : null;
            var time = Signed("SigningTime", Etsi)?.InnerText ?? Child(Signed("SignatureTime", Package2006), "Value")?.InnerText;
            return new ExcelSignature(signer ?? others.FirstOrDefault(), others, problems, uncovered)
            {
                Time = DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null,
                Purpose = Detail("SignatureComments"),
                Text = Detail("SignatureText"),
                Role = Signed("ClaimedRole", Etsi)?.InnerText,
                Line = Guid.TryParse(Detail("SetupID"), out var line) ? line : null,
            };
        }

        private static X509Certificate2 Certificate(byte[] content)
#if NET9_0_OR_GREATER
            => X509CertificateLoader.LoadCertificate(content);
#else
            => new(content);
#endif

        private static string[] KeptPrefixes(XmlElement? method) => Child(method, "InclusiveNamespaces")?.GetAttribute("PrefixList").Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];

        /// <param name="covered">Where to note the parts and, for relationships, their ids.</param>
        private static void Check(Package package, XmlElement signature, XmlElement reference, List<string> problems, List<XmlElement> signed, Dictionary<string, HashSet<string>?>? covered = null)
        {
            var uri = reference.GetAttribute("URI");
            var transforms = Children(Child(reference, "Transforms"), "Transform").ToList();
            byte[]? content = null;
            XmlNode? node = null;
            if (uri.StartsWith('#'))
            {
                if (ById(signature, uri[1..]) is not { } element) { problems.Add($"The signature lacks '{uri[1..]}'."); return; }
                node = element;
            }
            else
            {
                var name = uri.Split('?')[0];
                if (!name.StartsWith('/') || !PackagePartExists(package, name, out var part)) { problems.Add($"{name} is missing."); return; }
                if (uri.IndexOf("?ContentType=", StringComparison.Ordinal) is > 0 and var at && !string.Equals(Uri.UnescapeDataString(uri[(at + 13)..]), part.ContentType, StringComparison.OrdinalIgnoreCase)) { problems.Add($"{name} has another type than when it was signed."); return; }
                content = Read(part);
                HashSet<string>? ids = null;
                if (transforms.FirstOrDefault(t => t.GetAttribute("Algorithm") == RelationshipTransform) is { } choice)
                {
                    var byId = Children(choice, "RelationshipReference").Select(r => r.GetAttribute("SourceId")).ToHashSet();
                    var byType = Children(choice, "RelationshipsGroupReference").Select(r => r.GetAttribute("SourceType")).ToHashSet();
                    bool IsChosen(XmlElement e) => byId.Contains(e.GetAttribute("Id")) || byType.Contains(e.GetAttribute("Type"));
                    ids = Entries(content).Where(IsChosen).Select(e => e.GetAttribute("Id")).ToHashSet();
                    content = Transform(content, IsChosen);
                }
                if (covered != null) covered[part.Uri.ToString()] = ids;
            }
            foreach (var transform in transforms)
            {
                var algorithm = transform.GetAttribute("Algorithm");
                if (algorithm == RelationshipTransform) continue;
                if (!Canonical.Knows(algorithm)) throw new NotSupportedException($"The algorithm '{algorithm}' is not supported.");
                content = Canonical.Write(node ?? Canonical.Load(content!), algorithm, KeptPrefixes(transform));
                node = null;
            }
            var element2 = uri.StartsWith('#') ? ById(signature, uri[1..]) : null;
            content ??= Canonical.Write(node!);
            var expected = Convert.FromBase64String(Child(reference, "DigestValue")?.InnerText ?? "");
            if (!SignatureAlgorithms.Hash(Child(reference, "DigestMethod")?.GetAttribute("Algorithm"), content).AsSpan().SequenceEqual(expected)) problems.Add($"{(element2 != null ? "The signature" : uri.Split('?')[0])} was changed after signing.");
            else if (element2 != null) signed.Add(element2);
        }

        private static bool PackagePartExists(Package package, string name, out PackagePart part)
        {
            var uri = PackUriHelper.CreatePartUri(new Uri(name, UriKind.Relative));
            part = package.PartExists(uri) ? package.GetPart(uri) : null!;
            return part != null;
        }

        /// <summary>
        /// Something added later does not change what was signed, but the reader sees it all the same. Like Excel, take it for a
        /// change where it is of a kind Office knows; anything else has no effect there and is only reported.
        /// </summary>
        private static void CheckCoverage(Package package, Dictionary<string, HashSet<string>?> covered, List<string> problems, List<string> uncovered)
        {
            var (parts, relationships) = ContentOf(package);
            var missing = parts.Where(p => !covered.ContainsKey(p.Uri.ToString())).Select(p => p.Uri).ToHashSet();
            foreach (var (part, ids) in relationships)
            {
                var source = PackUriHelper.GetSourcePartUriFromRelationshipPartUri(part.Uri);
                bool isListed = covered.TryGetValue(part.Uri.ToString(), out var known);
                foreach (var entry in Entries(Read(part)).Where(e => ids.Contains(e.GetAttribute("Id"))))
                {
                    bool isSigned = isListed && (known == null || known.Contains(entry.GetAttribute("Id")));
                    var target = entry.GetAttribute("TargetMode") == "External" ? null : PackUriHelper.ResolvePartUri(source, new Uri(entry.GetAttribute("Target"), UriKind.RelativeOrAbsolute));
                    if (isSigned && (target == null || !missing.Contains(target))) continue;
                    var name = target?.ToString() ?? entry.GetAttribute("Target");
                    if (IsOfOffice(entry.GetAttribute("Type"))) problems.Add($"{name} was added after signing.");
                    else uncovered.Add(name);
                    if (target != null) missing.Remove(target);
                }
            }
            uncovered.AddRange(missing.Select(u => u.ToString()));
        }

        private static bool IsOfOffice(string type) => !type.EndsWith("/customXml", StringComparison.Ordinal) && !type.EndsWith("/customXmlProps", StringComparison.Ordinal)
            && (type.StartsWith("http://schemas.openxmlformats.org/officeDocument/", StringComparison.Ordinal) || type.StartsWith("http://purl.oclc.org/ooxml/", StringComparison.Ordinal) || type.StartsWith("http://schemas.microsoft.com/office/", StringComparison.Ordinal));

        #endregion

        /// <summary>Remove all signatures. The content stays as it is.</summary>
        public static byte[] Remove(byte[] file)
        {
            using var stream = new MemoryStream();
            stream.Write(file);
            using (var package = Package.Open(stream, FileMode.Open, FileAccess.ReadWrite))
            {
                foreach (var relation in package.GetRelationshipsByType(OriginRelation).ToList()) package.DeleteRelationship(relation.Id);
                foreach (var part in package.GetParts().Where(p => IsPart(p.ContentType)).ToList()) package.DeletePart(part.Uri);
            }
            return stream.ToArray();
        }
    }
}
