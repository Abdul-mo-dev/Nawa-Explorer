using System.Globalization;
using System.Xml.Linq;
using SkiaSharp;

namespace Nawa.Documents;

public static partial class PdfOfficeConverter
{
    private static byte[] BuildWord(IReadOnlyList<OfficePdfPage> pages,List<string> warnings,CancellationToken ct)
    {
        var package=new ArchivePackage(new WordDocumentFormat().Create("Converted PDF",""));var main=package.MainPart();var xml=package.Xml(main);var body=xml.Root!.Element(W+"body")!;body.RemoveNodes();var drawingId=1;
        foreach(var page in pages)
        {
            ct.ThrowIfCancellationRequested();var scale=Math.Min(1,1584/Math.Max(page.Width,page.Height));var pageWidth=Math.Max(144,page.Width*scale);var pageHeight=Math.Max(144,page.Height*scale);var usableWidth=pageWidth-72;
            var images=page.Images.ToList();var artwork=RasterArtwork(page);if(artwork is not null)images.Add(artwork);
            var remaining=images.OrderBy(x=>x.Box.Y).ToList();
            void AddPicture(OfficeImage image)
            {
                var fit=Math.Min(scale,usableWidth/image.Box.Width);var picture=WordPicture(package,main,image,fit,drawingId++);body.Add(new XElement(W+"p",picture));
            }
            foreach(var block in page.Blocks)
            {
                foreach(var image in remaining.Where(x=>x.Box.Bottom<=block.Box.Y+1).ToArray()){AddPicture(image);remaining.Remove(image);}
                if(block.Cells is not null&&block.Rows>0&&block.Columns>0)body.Add(WordTable(package,main,block,Math.Min(scale,usableWidth/block.Box.Width)));
                else body.Add(WordParagraph(package,main,block,scale));
            }
            foreach(var image in remaining)AddPicture(image);
            if(page.Blocks.Count==0&&images.Count==0)body.Add(new XElement(W+"p"));
            var section=new XElement(W+"sectPr",new XElement(W+"type",new XAttribute(W+"val","nextPage")),new XElement(W+"pgSz",new XAttribute(W+"w",Twips(pageWidth)),new XAttribute(W+"h",Twips(pageHeight))),new XElement(W+"pgMar",new XAttribute(W+"top",720),new XAttribute(W+"right",720),new XAttribute(W+"bottom",720),new XAttribute(W+"left",720),new XAttribute(W+"header",360),new XAttribute(W+"footer",360),new XAttribute(W+"gutter",0)));
            if(page.Number==pages[^1].Number)body.Add(section);else body.Add(new XElement(W+"p",new XElement(W+"pPr",section)));
        }
        package.SetXml(main,xml);return package.Build();
    }
    private static XElement WordParagraph(ArchivePackage package,string main,OfficeBlock block,double scale)
    {
        var properties=new XElement(W+"pPr");if(Rtl(block.Text))properties.Add(new XElement(W+"bidi"));
        properties.Add(new XElement(W+"spacing",new XAttribute(W+"before",0),new XAttribute(W+"after",80),new XAttribute(W+"line",240),new XAttribute(W+"lineRule","auto")));
        if(block.Kind=="heading")properties.Add(new XElement(W+"outlineLvl",new XAttribute(W+"val",Math.Clamp(block.Level-1,0,8))));
        var paragraph=new XElement(W+"p",properties);
        if(block.Lines.Count==0){paragraph.Add(WordRun(new(block.Text,11,"Arial",false,false,"000000",false,false,null),scale));return paragraph;}
        for(var line=0;line<block.Lines.Count;line++)
        {
            if(line>0)paragraph.Add(new XElement(W+"r",new XElement(W+"br")));string previous="";
            foreach(var word in block.Lines[line])
            {
                var run=WordRun(word with{Text=WordSeparator(previous,word.Text)+word.Text},scale);previous=word.Text;
                if(word.Link is { } link){var rid="pdfLink"+Guid.NewGuid().ToString("N");ExternalRelationship(package,main,rid,link);paragraph.Add(new XElement(W+"hyperlink",new XAttribute(R+"id",rid),run));}else paragraph.Add(run);
            }
        }
        return paragraph;
    }
    private static XElement WordRun(OfficeWord word,double scale)
    {
        var properties=new XElement(W+"rPr",new XElement(W+"rFonts",new XAttribute(W+"ascii",word.Font),new XAttribute(W+"hAnsi",word.Font),new XAttribute(W+"eastAsia",word.Font),new XAttribute(W+"cs",word.Font)));
        if(word.Bold){properties.Add(new XElement(W+"b"));properties.Add(new XElement(W+"bCs"));}if(word.Italic){properties.Add(new XElement(W+"i"));properties.Add(new XElement(W+"iCs"));}if(word.Strike)properties.Add(new XElement(W+"strike"));
        properties.Add(new XElement(W+"color",new XAttribute(W+"val",word.Color)),new XElement(W+"sz",new XAttribute(W+"val",Math.Clamp((int)Math.Round(word.Size*scale*2),2,800))),new XElement(W+"szCs",new XAttribute(W+"val",Math.Clamp((int)Math.Round(word.Size*scale*2),2,800))));
        if(word.Underline)properties.Add(new XElement(W+"u",new XAttribute(W+"val","single")));if(Rtl(word.Text))properties.Add(new XElement(W+"rtl"));
        return new XElement(W+"r",properties,new XElement(W+"t",new XAttribute(XNamespace.Xml+"space","preserve"),word.Text));
    }
    private static XElement WordTable(ArchivePackage package,string main,OfficeBlock block,double scale)
    {
        var cells=block.Cells!;var widths=ColumnWidths(block);var borderNames=new[]{"top","left","bottom","right","insideH","insideV"};
        var table=new XElement(W+"tbl",new XElement(W+"tblPr",new XElement(W+"tblW",new XAttribute(W+"w",Twips(block.Box.Width*scale)),new XAttribute(W+"type","dxa")),new XElement(W+"tblBorders",borderNames.Select(name=>new XElement(W+name,new XAttribute(W+"val","single"),new XAttribute(W+"sz",4),new XAttribute(W+"color","B8C0CC")))),new XElement(W+"tblLayout",new XAttribute(W+"type","fixed"))),new XElement(W+"tblGrid",widths.Select(width=>new XElement(W+"gridCol",new XAttribute(W+"w",Math.Max(20,Twips(width*scale)))))));
        for(var row=0;row<block.Rows;row++)
        {
            var outputRow=new XElement(W+"tr");
            for(var column=0;column<block.Columns;)
            {
                var source=cells.FirstOrDefault(cell=>row>=cell.Row&&row<cell.Row+cell.RowSpan&&column>=cell.Column&&column<cell.Column+cell.ColumnSpan);
                var span=source?.ColumnSpan??1;var properties=new XElement(W+"tcPr",new XElement(W+"tcW",new XAttribute(W+"w",Twips(widths.Skip(column).Take(span).Sum()*scale)),new XAttribute(W+"type","dxa")));
                if(span>1)properties.Add(new XElement(W+"gridSpan",new XAttribute(W+"val",span)));
                if(source?.RowSpan>1)properties.Add(new XElement(W+"vMerge",new XAttribute(W+"val",row==source.Row?"restart":"continue")));
                XElement content;
                if(source is not null&&row==source.Row){var lines=source.Text.Split('\n').Select(line=>(IReadOnlyList<OfficeWord>)new[]{(source.Words.FirstOrDefault()??new OfficeWord("",11,"Arial",false,false,"000000",false,false,null)) with{Text=line}}).ToArray();content=WordParagraph(package,main,new("paragraph",0,source.Text,source.Box,lines),scale);}else content=new XElement(W+"p");
                outputRow.Add(new XElement(W+"tc",properties,content));column+=span;
            }
            table.Add(outputRow);
        }
        return table;
    }
    private static double[] ColumnWidths(OfficeBlock block)
    {
        var boundaries=new double[block.Columns+1];boundaries[0]=block.Box.X;boundaries[^1]=block.Box.Right;
        for(var column=1;column<block.Columns;column++)boundaries[column]=block.Cells!.Where(cell=>cell.Column==column).Select(cell=>cell.Box.X).Concat(block.Cells!.Where(cell=>cell.Column+cell.ColumnSpan==column).Select(cell=>cell.Box.Right)).DefaultIfEmpty(block.Box.X+block.Box.Width*column/block.Columns).Average();
        for(var i=1;i<boundaries.Length;i++)boundaries[i]=Math.Max(boundaries[i-1]+.5,boundaries[i]);return Enumerable.Range(0,block.Columns).Select(i=>boundaries[i+1]-boundaries[i]).ToArray();
    }
    private static XElement WordPicture(ArchivePackage package,string main,OfficeImage image,double scale,int id)
    {
        XNamespace wp="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";XNamespace pic="http://schemas.openxmlformats.org/drawingml/2006/picture";
        var path="word/media/pdf-image-"+id+".png";var rid="pdfPicture"+id;package.SetBytes(path,image.Png);package.AddContentType(path,"image/png");package.AddRelationship(main,rid,R.NamespaceName+"/image","/"+path);
        var width=Emu(image.Box.Width*scale);var height=Emu(image.Box.Height*scale);
        return new XElement(W+"r",new XElement(W+"drawing",new XElement(wp+"inline",new XAttribute("distT",0),new XAttribute("distB",0),new XAttribute("distL",0),new XAttribute("distR",0),new XElement(wp+"extent",new XAttribute("cx",width),new XAttribute("cy",height)),new XElement(wp+"docPr",new XAttribute("id",id),new XAttribute("name",image.Name)),new XElement(wp+"cNvGraphicFramePr",new XElement(A+"graphicFrameLocks",new XAttribute("noChangeAspect",1))),new XElement(A+"graphic",new XElement(A+"graphicData",new XAttribute("uri",pic.NamespaceName),new XElement(pic+"pic",new XElement(pic+"nvPicPr",new XElement(pic+"cNvPr",new XAttribute("id",id),new XAttribute("name",image.Name)),new XElement(pic+"cNvPicPr")),new XElement(pic+"blipFill",new XElement(A+"blip",new XAttribute(R+"embed",rid)),new XElement(A+"stretch",new XElement(A+"fillRect"))),new XElement(pic+"spPr",Transform(A,image.Box with{X=0,Y=0,Width=image.Box.Width*scale,Height=image.Box.Height*scale}),new XElement(A+"prstGeom",new XAttribute("prst","rect"),new XElement(A+"avLst")))))))));
    }
    private static OfficeImage? RasterArtwork(OfficePdfPage page)
    {
        var vectors=page.Vectors.Where(vector=>!(vector.Fill is "FFFFFF" or null&&vector.Stroke is null)&&!page.Blocks.Where(block=>block.Cells is not null).Any(table=>table.Box.Contains(vector.Box.X,vector.Box.Y)&&table.Box.Contains(vector.Box.Right,vector.Box.Bottom))).ToArray();if(vectors.Length==0)return null;
        var left=vectors.Min(v=>v.Box.X);var top=vectors.Min(v=>v.Box.Y);var right=vectors.Max(v=>v.Box.Right);var bottom=vectors.Max(v=>v.Box.Bottom);var box=new OfficeBox(left,top,Math.Max(1,right-left),Math.Max(1,bottom-top));var scale=Math.Min(2,2048/Math.Max(box.Width,box.Height));
        using var bitmap=new SKBitmap(Math.Max(1,(int)Math.Ceiling(box.Width*scale)),Math.Max(1,(int)Math.Ceiling(box.Height*scale)),SKColorType.Bgra8888,SKAlphaType.Premul);using var canvas=new SKCanvas(bitmap);canvas.Clear(SKColors.Transparent);canvas.Scale((float)scale);canvas.Translate((float)-left,(float)-top);
        foreach(var vector in vectors)
        {
            canvas.Save();canvas.Translate((float)vector.Box.X,(float)vector.Box.Y);
            foreach(var item in DrawingMlGeometry.Read(vector.Geometry,vector.Box.Width,vector.Box.Height))
            {
                using var path=SKPath.ParseSvgPathData(item!["data"]!.GetValue<string>());using var paint=new SKPaint{IsAntialias=true};
                if(vector.Fill is not null&&item["fill"]!.GetValue<string>()!="none"){paint.Color=SKColor.Parse("#"+vector.Fill).WithAlpha((byte)Math.Clamp(vector.FillOpacity*255,0,255));canvas.DrawPath(path,paint);}
                if(vector.Stroke is not null&&item["stroke"]!.GetValue<bool>()){paint.Color=SKColor.Parse("#"+vector.Stroke).WithAlpha((byte)Math.Clamp(vector.StrokeOpacity*255,0,255));paint.Style=SKPaintStyle.Stroke;paint.StrokeWidth=(float)Math.Max(.1,vector.StrokeWidth);canvas.DrawPath(path,paint);}
            }
            canvas.Restore();
        }
        using var image=SKImage.FromBitmap(bitmap);using var data=image.Encode(SKEncodedImageFormat.Png,100);return new(data.ToArray(),box,"PDF vector artwork");
    }
    private static XElement Transform(XNamespace ns,OfficeBox box)=>new(ns+"xfrm",new XElement(A+"off",new XAttribute("x",Emu(box.X)),new XAttribute("y",Emu(box.Y))),new XElement(A+"ext",new XAttribute("cx",Math.Max(1,Emu(box.Width))),new XAttribute("cy",Math.Max(1,Emu(box.Height)))));
    private static void ExternalRelationship(ArchivePackage package,string owner,string id,string target)
    {
        package.AddRelationship(owner,id,R.NamespaceName+"/hyperlink",target);var path=ArchivePackage.RelationshipsPart(owner);var xml=package.Xml(path);xml.Root!.Elements().Single(x=>x.Attribute("Id")?.Value==id).SetAttributeValue("TargetMode","External");package.SetXml(path,xml);
    }
}
