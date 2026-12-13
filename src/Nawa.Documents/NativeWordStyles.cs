using System.Xml.Linq;

namespace Nawa.Documents;

/// <summary>Small built-in paragraph style set used by the native ribbon and newly created documents.</summary>
internal static class NativeWordStyles
{
    internal static readonly string[] Names = ["Normal", "Title", "Heading1", "Heading2", "Heading3", "Heading4", "Heading5", "Heading6", "Quote"];
    internal static void Ensure(ProEdit.Documents.Document document)
    {
        if (Names.All(document.Styles.ParagraphStyles.ContainsKey)) return;
        var package = new ArchivePackage(new WordDocumentFormat().Create("Styles", "")); AddTo(package); var styles = NativeWordDocumentCodec.Load(package.Build()).Styles;
        foreach (var name in Names) if (!document.Styles.ParagraphStyles.ContainsKey(name)) document.Styles.ParagraphStyles[name] = styles.ParagraphStyles[name];
    }
    internal static void AddTo(ArchivePackage package)
    {
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var styles = new XElement(w + "styles");
        foreach (var id in Names)
        {
            var style = new XElement(w + "style", new XAttribute(w + "type", "paragraph"), new XAttribute(w + "styleId", id));
            if (id == "Normal") style.SetAttributeValue(w + "default", "1");
            style.Add(new XElement(w + "name", new XAttribute(w + "val", id.StartsWith("Heading", StringComparison.Ordinal) ? "Heading " + id[7..] : id)));
            if (id != "Normal") style.Add(new XElement(w + "basedOn", new XAttribute(w + "val", "Normal")));
            style.Add(new XElement(w + "next", new XAttribute(w + "val", "Normal")), new XElement(w + "qFormat"));
            var paragraph = new XElement(w + "pPr"); var run = new XElement(w + "rPr");
            run.Add(new XElement(w + "rFonts", new XAttribute(w + "ascii", "Calibri"), new XAttribute(w + "hAnsi", "Calibri"), new XAttribute(w + "eastAsia", "Yu Gothic"), new XAttribute(w + "cs", "Noto Naskh Arabic")));
            var size = 22;
            if (id.StartsWith("Heading", StringComparison.Ordinal))
            {
                var level = int.Parse(id[7..], System.Globalization.CultureInfo.InvariantCulture); size = 36 - (level - 1) * 2;
                paragraph.Add(new XElement(w + "keepNext"), new XElement(w + "keepLines"), new XElement(w + "spacing", new XAttribute(w + "before", 240), new XAttribute(w + "after", 120)), new XElement(w + "outlineLvl", new XAttribute(w + "val", level - 1)));
                run.Add(new XElement(w + "b"));
            }
            else if (id == "Title") { size = 52; paragraph.Add(new XElement(w + "spacing", new XAttribute(w + "after", 240))); }
            else if (id == "Quote") { paragraph.Add(new XElement(w + "ind", new XAttribute(w + "left", 720), new XAttribute(w + "right", 720))); run.Add(new XElement(w + "i")); }
            run.Add(new XElement(w + "sz", new XAttribute(w + "val", size)));
            style.Add(paragraph, run); styles.Add(style);
        }
        const string path = "word/styles.xml";
        package.SetXml(path, new XDocument(styles));
        package.AddRelationship(package.MainPart(), "nawaStyles", ArchivePackage.RelationshipIds.NamespaceName + "/styles", "styles.xml");
        package.AddContentType(path, "application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml");
    }
}
