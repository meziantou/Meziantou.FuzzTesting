using System.Xml;
using System.Xml.Linq;

namespace Meziantou.FuzzTesting.Runtime;

// Lookups of names in XML. On a miss, the wrappers record the names that are in the document compared with the expected
// name (an element has its name twice, in its start and end tags: input-to-state also replaces both), and the missing
// element or attribute for the dictionary.
public static unsafe partial class CmpLog
{
    private const int MaxEnumeratedNodes = 64;

    public static string? XmlReaderGetAttribute(XmlReader reader, string name, int site)
    {
        var result = reader.GetAttribute(name);
        if (result is null && CanRecord(site)) RecordXmlAttribute(GetAttributeNames(reader), name, site);
        return result;
    }

    public static bool XmlReaderMoveToAttribute(XmlReader reader, string name, int site)
    {
        var result = reader.MoveToAttribute(name);
        if (!result && CanRecord(site)) RecordXmlAttribute(GetAttributeNames(reader), name, site);
        return result;
    }

    public static bool XmlReaderIsStartElement(XmlReader reader, string name, int site)
    {
        var result = reader.IsStartElement(name);
        if (!result && CanRecord(site)) RecordXmlElement(GetElementName(reader, static r => r.Name), name, site);
        return result;
    }

    public static bool XmlReaderIsStartElementNamespace(XmlReader reader, string localname, string ns, int site)
    {
        var result = reader.IsStartElement(localname, ns);
        if (!result && CanRecord(site))
        {
            RecordXmlElement(GetElementName(reader, static r => r.LocalName), localname, site);
            RecordXmlNames(GetElementName(reader, static r => r.NamespaceURI), ns, site);
        }

        return result;
    }

    public static string XmlElementGetAttribute(XmlElement element, string name, int site)
    {
        var result = element.GetAttribute(name);
        if (result.Length == 0 && CanRecord(site) && !element.HasAttribute(name)) RecordXmlAttribute(GetAttributeNames(element), name, site);
        return result;
    }

    public static bool XmlElementHasAttribute(XmlElement element, string name, int site)
    {
        var result = element.HasAttribute(name);
        if (!result && CanRecord(site)) RecordXmlAttribute(GetAttributeNames(element), name, site);
        return result;
    }

    public static XmlElement? XmlNodeGetItem(XmlNode node, string name, int site)
    {
        var result = node[name];
        if (result is null && CanRecord(site)) RecordXmlElement(node.ChildNodes.OfType<XmlElement>().Select(static child => child.Name), name, site);
        return result;
    }

    public static XmlAttribute? XmlAttributeCollectionGetItem(XmlAttributeCollection attributes, string name, int site)
    {
        var result = attributes[name];
        if (result is null && CanRecord(site)) RecordXmlAttribute(attributes.Cast<XmlAttribute>().Select(static attribute => attribute.Name), name, site);
        return result;
    }

    public static XElement? XContainerElement(XContainer container, XName name, int site)
    {
        var result = container.Element(name);
        if (result is null && CanRecord(site)) RecordXNames(container.Elements().Select(static element => element.Name), name, isElement: true, site);
        return result;
    }

    public static IEnumerable<XElement> XContainerElements(XContainer container, XName? name, int site)
    {
        // The result is lazy: the document is read once here, without running code of the target
        var result = container.Elements(name);
        if (CanRecord(site) && name is not null && container.Element(name) is null)
        {
            RecordXNames(container.Elements().Select(static element => element.Name), name, isElement: true, site);
        }

        return result;
    }

    public static IEnumerable<XElement> XContainerDescendants(XContainer container, XName? name, int site)
    {
        var result = container.Descendants(name);
        if (CanRecord(site) && name is not null && !container.Descendants(name).Any())
        {
            RecordXNames(container.Descendants().Select(static element => element.Name), name, isElement: true, site);
        }

        return result;
    }

    public static XAttribute? XElementAttribute(XElement element, XName name, int site)
    {
        var result = element.Attribute(name);
        if (result is null && CanRecord(site)) RecordXNames(element.Attributes().Where(static attribute => !attribute.IsNamespaceDeclaration).Select(static attribute => attribute.Name), name, isElement: false, site);
        return result;
    }

    public static bool XNameEquality(XName? left, XName? right, int site)
    {
        var result = left == right;
        if (CanRecord(site)) RecordXName(left, right, result, site);
        return result;
    }

    public static bool XNameInequality(XName? left, XName? right, int site)
    {
        var result = left == right;
        if (CanRecord(site)) RecordXName(left, right, result, site);
        return !result;
    }

    private static void RecordXName(XName? left, XName? right, bool result, int site)
    {
        if (left is null || right is null)
            return;

        if (result || left.LocalName != right.LocalName)
        {
            String(left.LocalName, right.LocalName, site, CmpKind.StringEquals, left.LocalName == right.LocalName);
        }

        if (left.NamespaceName != right.NamespaceName)
        {
            String(left.NamespaceName, right.NamespaceName, site, CmpKind.StringEquals, result: false);
        }
    }

    private static void RecordXNames(IEnumerable<XName> names, XName? expected, bool isElement, int site)
    {
        if (expected is null)
            return;

        // The local name is right, but not the namespace
        var namespaces = names.Where(name => name.LocalName == expected.LocalName).Select(static name => name.NamespaceName);
        RecordXmlNames(namespaces, expected.NamespaceName, site);
        var localNames = names.Select(static name => name.LocalName);
        if (isElement)
        {
            RecordXmlElement(localNames, expected.LocalName, site);
        }
        else
        {
            RecordXmlAttribute(localNames, expected.LocalName, site);
        }
    }

    private static void RecordXmlElement(IEnumerable<string> names, string? expected, int site)
    {
        RecordXmlNames(names, expected, site);
        if (!string.IsNullOrEmpty(expected))
        {
            DictionaryWord("<" + expected + "></" + expected + ">", site, CmpKind.KeyLookup);
        }
    }

    private static void RecordXmlAttribute(IEnumerable<string> names, string? expected, int site)
    {
        RecordXmlNames(names, expected, site);
        if (!string.IsNullOrEmpty(expected))
        {
            DictionaryWord(" " + expected + "=\"\"", site, CmpKind.KeyLookup);
        }
    }

    private static void RecordXmlNames(IEnumerable<string> names, string? expected, int site)
    {
        if (string.IsNullOrEmpty(expected))
            return;

        try
        {
            string[] found = [.. names.Take(MaxEnumeratedNodes).Where(name => name.Length > 0 && name != expected).Distinct(StringComparer.Ordinal)];
            foreach (var name in Rotate(found, site, MaxKeyCandidates))
            {
                String(name, expected, site, CmpKind.KeyLookup, result: false);
            }
        }
        catch (Exception)
        {
            // Never change the behavior of the target
        }
    }

    private static IEnumerable<string> GetElementName(XmlReader reader, Func<XmlReader, string> getName)
        => reader.NodeType == XmlNodeType.Element ? [getName(reader)] : [];

    private static IEnumerable<string> GetAttributeNames(XmlElement element)
        => element.Attributes.Cast<XmlAttribute>().Select(static attribute => attribute.Name);

    /// <summary>
    /// The names of the attributes of the current element. Reading them moves the reader: only for the readers of the
    /// framework, on an element, where <c>MoveToElement</c> restores the position.
    /// </summary>
    private static List<string> GetAttributeNames(XmlReader reader)
    {
        var result = new List<string>();
        if (reader.GetType().Assembly != typeof(XmlReader).Assembly || reader.NodeType != XmlNodeType.Element)
            return result;

        try
        {
            AddNames(reader, result);
        }
        catch (Exception)
        {
            // Never change the behavior of the target
        }

        return result;
    }

    private static void AddNames(XmlReader reader, List<string> result)
    {
        try
        {
            var count = Math.Min(reader.AttributeCount, MaxEnumeratedNodes);
            for (var i = 0; i < count; i++)
            {
                reader.MoveToAttribute(i);
                result.Add(reader.Name);
            }
        }
        finally
        {
            reader.MoveToElement();
        }
    }
}
