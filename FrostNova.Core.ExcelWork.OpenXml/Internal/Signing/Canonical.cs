using System.Text;
using System.Xml;

namespace FrostNova.Core.ExcelWork.Internal.Signing
{
    /// <summary>
    /// Canonical XML 1.0 and Exclusive XML Canonicalization: the one way to write a piece of XML that signatures are
    /// calculated from.
    /// </summary>
    internal static class Canonical
    {
        public const string Inclusive = "http://www.w3.org/TR/2001/REC-xml-c14n-20010315", Exclusive = "http://www.w3.org/2001/10/xml-exc-c14n#", Version11 = "http://www.w3.org/2006/12/xml-c14n11";
        private const string Names = "http://www.w3.org/2000/xmlns/", Xml = "http://www.w3.org/XML/1998/namespace";

        public static bool Knows(string? algorithm) => algorithm?.Replace("#WithComments", "").Replace("WithComments", "") is Inclusive or Exclusive or Version11;

        public static XmlDocument Load(byte[] content)
        {
            var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            using var reader = XmlReader.Create(new MemoryStream(content), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            document.Load(reader);
            return document;
        }

        /// <param name="kept">The prefixes that the exclusive form treats like the inclusive one.</param>
        public static byte[] Write(XmlNode node, string algorithm = Inclusive, IReadOnlyCollection<string>? kept = null)
        {
            var text = new StringBuilder();
            var writer = new Writer(text, algorithm.StartsWith(Exclusive, StringComparison.Ordinal), algorithm.EndsWith("WithComments", StringComparison.Ordinal), kept ?? []);
            if (node is XmlDocument document) writer.Document(document);
            else writer.Element((XmlElement)node, [], isApex: true);
            return Encoding.UTF8.GetBytes(text.ToString());
        }

        private sealed class Writer(StringBuilder text, bool isExclusive, bool withComments, IReadOnlyCollection<string> kept)
        {
            public void Document(XmlDocument document)
            {
                bool isAfter = false;
                foreach (XmlNode child in document.ChildNodes)
                {
                    if (child is XmlElement element)
                    {
                        Element(element, [], isApex: true);
                        isAfter = true;
                    }
                    else if (child is XmlProcessingInstruction || child is XmlComment && withComments)
                    {
                        if (isAfter) text.Append('\n');
                        Other(child);
                        if (!isAfter) text.Append('\n');
                    }
                }
            }

            private void Other(XmlNode node)
            {
                switch (node)
                {
                    case XmlProcessingInstruction p:
                        text.Append("<?").Append(p.Target);
                        if (p.Data.Length > 0) text.Append(' ').Append(p.Data.Replace("\r", "&#xD;"));
                        text.Append("?>");
                        break;
                    case XmlComment c when withComments:
                        text.Append("<!--").Append(c.Data.Replace("\r", "&#xD;")).Append("-->");
                        break;
                    case XmlCharacterData and not XmlComment:
                        text.Append(node.Value!.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\r", "&#xD;"));
                        break;
                }
            }

            /// <param name="written">The namespaces that the elements around have written, by prefix.</param>
            public void Element(XmlElement element, Dictionary<string, string> written, bool isApex = false)
            {
                var spaces = new SortedDictionary<string, string>(StringComparer.Ordinal);
                var attributes = new List<XmlAttribute>();
                // The first element takes over what applies to it from those around.
                for (XmlNode? from = element; from is XmlElement; from = isApex ? from.ParentNode : null)
                {
                    foreach (XmlAttribute a in from.Attributes!)
                    {
                        if (a.NamespaceURI == Names) spaces.TryAdd(a.Prefix.Length == 0 ? "" : a.LocalName, a.Value);
                        else if (from == element || !isExclusive && a.NamespaceURI == Xml && a.LocalName != "id" && !attributes.Any(b => b.NamespaceURI == Xml && b.LocalName == a.LocalName)) attributes.Add(a);
                    }
                }
                if (isExclusive)
                {
                    // Only what the element itself uses.
                    var used = attributes.Where(a => a.Prefix.Length > 0 && a.NamespaceURI != Xml).Select(a => a.Prefix).Append(element.Prefix).ToHashSet();
                    foreach (var prefix in spaces.Keys.Where(p => !used.Contains(p) && !kept.Contains(p.Length == 0 ? "#default" : p)).ToList()) spaces.Remove(prefix);
                    foreach (var prefix in used) if (prefix != "xml") spaces[prefix] = element.GetNamespaceOfPrefix(prefix);
                }
                var inside = new Dictionary<string, string>(written);
                text.Append('<').Append(element.Name);
                foreach (var (prefix, uri) in spaces)
                {
                    if (prefix == "xml" || uri == written.GetValueOrDefault(prefix, prefix.Length == 0 ? "" : "\0")) continue;
                    text.Append(prefix.Length == 0 ? " xmlns=\"" : $" xmlns:{prefix}=\"");
                    Value(uri);
                    inside[prefix] = uri;
                }
                foreach (var a in attributes.OrderBy(a => a.NamespaceURI, StringComparer.Ordinal).ThenBy(a => a.LocalName, StringComparer.Ordinal))
                {
                    text.Append(' ').Append(a.Name).Append("=\"");
                    Value(a.Value);
                }
                text.Append('>');
                foreach (XmlNode child in element.ChildNodes) if (child is XmlElement e) Element(e, inside); else Other(child);
                text.Append("</").Append(element.Name).Append('>');
            }

            private void Value(string value)
                => text.Append(value.Replace("&", "&amp;").Replace("<", "&lt;").Replace("\"", "&quot;").Replace("\t", "&#x9;").Replace("\n", "&#xA;").Replace("\r", "&#xD;")).Append('"');
        }
    }
}
