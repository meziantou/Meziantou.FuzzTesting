using System.Xml;
using System.Xml.Linq;
using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Runtime;

namespace SelfFuzz;

public static class XmlHookTargets
{
    private const string Sample = "<a x='1' p:y='2' xmlns:p='n'><b/>text<p:c z=''>t</p:c></a>";

    /// <summary>The hooks of the XML documents do what the methods do.</summary>
    [FuzzTarget(MaxLength = 256)]
    [FuzzSeed("\u0001\0b\\ n\\ " + Sample)]
    [FuzzSeed("\u0002\u0001p:y\\ n\\ " + Sample)]
    [FuzzSeed("\u0003\0c\\ n\\ " + Sample)]
    public static void Documents(FuzzInput input)
    {
        var position = (int)input.ReadByte();
        var isNull = input.ReadByte() == 255;
        var name = isNull ? null! : input.ReadString();
        var ns = input.ReadString();
        var xml = input.ReadRemainingString();

        var document = new XmlDocument { XmlResolver = null };
        XDocument linq;
        try
        {
            using (var reader = CreateReader(xml))
            {
                document.Load(reader);
            }

            using var linqReader = CreateReader(xml);
            linq = XDocument.Load(linqReader);
        }
        catch (XmlException)
        {
            return;
        }

        var elements = document.SelectNodes("//*")!;
        var element = (XmlElement)elements[position % elements.Count]!;
        HookAssert.Same("XmlElement.GetAttribute", () => element.GetAttribute(name), site => CmpLog.XmlElementGetAttribute(element, name, site));
        HookAssert.Same("XmlElement.HasAttribute", () => element.HasAttribute(name), site => CmpLog.XmlElementHasAttribute(element, name, site));
        HookAssert.Same("XmlNode[]", () => element[name], site => CmpLog.XmlNodeGetItem(element, name, site));
        HookAssert.Same("XmlNode[]", () => document[name], site => CmpLog.XmlNodeGetItem(document, name, site));
        HookAssert.Same("XmlAttributeCollection[]", () => element.Attributes[name], site => CmpLog.XmlAttributeCollectionGetItem(element.Attributes, name, site));

        XName? xname = null;
        try
        {
            xname = isNull ? null : XName.Get(name, ns);
        }
        catch (Exception ex) when (ex is XmlException or ArgumentException)
        {
            // Not the name of an element
        }

        var linqElements = linq.Descendants().ToArray();
        var linqElement = linqElements[position % linqElements.Length];
        foreach (var container in (XContainer[])[linq, linqElement])
        {
            HookAssert.Same("XContainer.Element", () => container.Element(xname!), site => CmpLog.XContainerElement(container, xname!, site));
            HookAssert.Same("XContainer.Elements", () => container.Elements(xname).ToArray(), site => CmpLog.XContainerElements(container, xname, site).ToArray());
            HookAssert.Same("XContainer.Descendants", () => container.Descendants(xname).ToArray(), site => CmpLog.XContainerDescendants(container, xname, site).ToArray());
        }

        HookAssert.Same("XElement.Attribute", () => linqElement.Attribute(xname!), site => CmpLog.XElementAttribute(linqElement, xname!, site));
        HookAssert.Same("==", () => linqElement.Name == xname, site => CmpLog.XNameEquality(linqElement.Name, xname, site));
        HookAssert.Same("!=", () => linqElement.Name != xname, site => CmpLog.XNameInequality(linqElement.Name, xname, site));
    }

    /// <summary>The hooks of <see cref="XmlReader"/> do what the methods do, and leave the reader at the same place.</summary>
    [FuzzTarget(MaxLength = 256)]
    [FuzzSeed("\u0001\0b\\ n\\ " + Sample)]
    [FuzzSeed("\u0002\u0001p:y\\ n\\ " + Sample)]
    [FuzzSeed("\u0003\u0002c\\ n\\ " + Sample)]
    public static void Readers(FuzzInput input)
    {
        var position = input.ReadByte() % 16;
        var attribute = (int)input.ReadByte();
        var name = attribute == 255 ? null! : input.ReadString();
        var ns = input.ReadString();
        var xml = input.ReadRemainingString();

        Same("GetAttribute", reader => reader.GetAttribute(name), (reader, site) => CmpLog.XmlReaderGetAttribute(reader, name, site));
        Same("MoveToAttribute", reader => reader.MoveToAttribute(name), (reader, site) => CmpLog.XmlReaderMoveToAttribute(reader, name, site));
        Same("IsStartElement", reader => reader.IsStartElement(name), (reader, site) => CmpLog.XmlReaderIsStartElement(reader, name, site));
        Same("IsStartElement", reader => reader.IsStartElement(name, ns), (reader, site) => CmpLog.XmlReaderIsStartElementNamespace(reader, name, ns, site));

        void Same<T>(string method, Func<XmlReader, T> expected, Func<XmlReader, int, T> hook)
        {
            // Each one has its reader, moved to the same node
            using var reader1 = CreateReader(xml);
            using var reader2 = CreateReader(xml);
            if (!TryMove(reader1) || !TryMove(reader2))
                return;

            HookAssert.Same("XmlReader." + method, () => expected(reader1), site => hook(reader2, site));
            HookAssert.Same("The state after XmlReader." + method, () => GetState(reader1), _ => GetState(reader2));

            // Including for the next nodes
            HookAssert.Same("XmlReader.Read after XmlReader." + method, () => (reader1.Read(), GetState(reader1)), _ => (reader2.Read(), GetState(reader2)));
        }

        bool TryMove(XmlReader reader)
        {
            try
            {
                for (var i = 0; i < position; i++)
                {
                    reader.Read();
                }

                if ((attribute & 1) != 0 && reader.AttributeCount > 0)
                {
                    reader.MoveToAttribute((attribute >> 1) % reader.AttributeCount);
                    if ((attribute & 0x40) != 0)
                    {
                        reader.ReadAttributeValue();
                    }
                }

                return true;
            }
            catch (XmlException)
            {
                return false;
            }
        }
    }

    private static (XmlNodeType NodeType, string Name, string Value, int Depth, int AttributeCount, ReadState ReadState) GetState(XmlReader reader)
        => (reader.NodeType, reader.Name, reader.Value, reader.Depth, reader.AttributeCount, reader.ReadState);

    private static XmlReader CreateReader(string xml)
        => XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
}
