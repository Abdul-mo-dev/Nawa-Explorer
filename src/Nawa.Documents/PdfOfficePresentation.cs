using System.Xml.Linq;

namespace Nawa.Documents;

public static partial class PdfOfficeConverter
{
    private static byte[] BuildPresentation(IReadOnlyList<OfficePdfPage> pages,CancellationToken ct)
    {
        var package=new ArchivePackage(new PresentationDocumentFormat().Create("Converted PDF",""));var main=package.MainPart();var xml=package.Xml(main);var ids=xml.Root!.Element(P+"sldIdLst")!;
        var originalPart=package.RelatedPart(main,ids.Elements().First().Attribute(R+"id")!.Value);var layoutRelation=package.Xml(ArchivePackage.RelationshipsPart(originalPart)).Root!.Elements().Single(x=>x.Attribute("Type")?.Value.EndsWith("/slideLayout",StringComparison.Ordinal)==true);var layout=ArchivePackage.ResolvePart(originalPart,layoutRelation.Attribute("Target")!.Value);
        ids.RemoveNodes();var sourceWidth=pages[0].Width;var sourceHeight=pages[0].Height;var slideFit=Math.Min(1,4032/Math.Max(sourceWidth,sourceHeight));var width=Math.Max(72,sourceWidth*slideFit);var height=Math.Max(72,sourceHeight*slideFit);
        xml.Root.Element(P+"sldSz")!.SetAttributeValue("cx",Emu(width));xml.Root.Element(P+"sldSz")!.SetAttributeValue("cy",Emu(height));
        foreach(var page in pages)
        {
            ct.ThrowIfCancellationRequested();var part=$"ppt/slides/nawa-pdf-{page.Number}.xml";var rid="pdfSlide"+page.Number;var scale=Math.Min(width/page.Width,height/page.Height);var left=(width-page.Width*scale)/2;var top=(height-page.Height*scale)/2;
            OfficeBox Fit(OfficeBox box)=>new(left+box.X*scale,top+box.Y*scale,box.Width*scale,box.Height*scale);
            var tree=new XElement(P+"spTree",new XElement(P+"nvGrpSpPr",new XElement(P+"cNvPr",new XAttribute("id",1),new XAttribute("name","")),new XElement(P+"cNvGrpSpPr"),new XElement(P+"nvPr")),new XElement(P+"grpSpPr",new XElement(A+"xfrm",new XElement(A+"off",new XAttribute("x",0),new XAttribute("y",0)),new XElement(A+"ext",new XAttribute("cx",0),new XAttribute("cy",0)),new XElement(A+"chOff",new XAttribute("x",0),new XAttribute("y",0)),new XElement(A+"chExt",new XAttribute("cx",0),new XAttribute("cy",0)))));var id=2;
            foreach(var vector in page.Vectors)
            {
                var properties=new XElement(P+"spPr",Transform(A,Fit(vector.Box)),new XElement(vector.Geometry),DrawingFill(vector.Fill,vector.FillOpacity),new XElement(A+"ln",new XAttribute("w",Math.Max(1,Emu(vector.StrokeWidth*scale))),DrawingFill(vector.Stroke,vector.StrokeOpacity)));
                tree.Add(new XElement(P+"sp",ShapeIdentity(id++,"PDF vector"),properties));
            }
            foreach(var image in page.Images)
            {
                var imagePart=$"ppt/media/pdf-{page.Number}-{id}.png";var imageRid="pdfPicture"+id;package.SetBytes(imagePart,image.Png);package.AddContentType(imagePart,"image/png");package.AddRelationship(part,imageRid,R.NamespaceName+"/image","/"+imagePart);
                tree.Add(new XElement(P+"pic",new XElement(P+"nvPicPr",new XElement(P+"cNvPr",new XAttribute("id",id++),new XAttribute("name",image.Name)),new XElement(P+"cNvPicPr",new XElement(A+"picLocks",new XAttribute("noChangeAspect",1))),new XElement(P+"nvPr")),new XElement(P+"blipFill",new XElement(A+"blip",new XAttribute(R+"embed",imageRid)),new XElement(A+"stretch",new XElement(A+"fillRect"))),new XElement(P+"spPr",Transform(A,Fit(image.Box)),new XElement(A+"prstGeom",new XAttribute("prst","rect"),new XElement(A+"avLst")))));
            }
            foreach(var block in page.Blocks)
            {
                if(block.Cells is not null&&block.Rows>0&&block.Columns>0){tree.Add(SlideTable(block,Fit(block.Box),scale,id++));continue;}
                var box=Fit(block.Box);box=box with{Height=Math.Max(box.Height,block.Lines.SelectMany(line=>line).Select(word=>word.Size*scale*1.2).DefaultIfEmpty(12).Max())};
                var paragraphs=block.Lines.Count>0?block.Lines.Select(line=>SlideParagraph(line,scale,Rtl(block.Text))).ToArray():[SlideParagraph([new OfficeWord(block.Text,11,"Arial",false,false,"000000",false,false,null)],scale,Rtl(block.Text))];
                tree.Add(new XElement(P+"sp",ShapeIdentity(id++,"PDF "+block.Kind,true),new XElement(P+"spPr",Transform(A,box),new XElement(A+"prstGeom",new XAttribute("prst","rect"),new XElement(A+"avLst")),new XElement(A+"noFill"),new XElement(A+"ln",new XElement(A+"noFill"))),new XElement(P+"txBody",new XElement(A+"bodyPr",new XAttribute("wrap","none"),new XAttribute("lIns",0),new XAttribute("rIns",0),new XAttribute("tIns",0),new XAttribute("bIns",0),new XAttribute("anchor","t"),new XElement(A+"noAutofit")),new XElement(A+"lstStyle"),paragraphs)));
            }
            package.SetXml(part,new XDocument(new XElement(P+"sld",new XElement(P+"cSld",tree),new XElement(P+"clrMapOvr",new XElement(A+"masterClrMapping")))));
            package.AddRelationship(part,"pdfLayout",R.NamespaceName+"/slideLayout","/"+layout);package.AddContentType(part,"application/vnd.openxmlformats-officedocument.presentationml.slide+xml");package.AddRelationship(main,rid,R.NamespaceName+"/slide","/"+part);ids.Add(new XElement(P+"sldId",new XAttribute("id",255+page.Number),new XAttribute(R+"id",rid)));
        }
        package.SetXml(main,xml);return package.Build();
    }
    private static XElement ShapeIdentity(int id,string name,bool textBox=false)=>new(P+"nvSpPr",new XElement(P+"cNvPr",new XAttribute("id",id),new XAttribute("name",name)),new XElement(P+"cNvSpPr",textBox?new XAttribute("txBox",1):null),new XElement(P+"nvPr"));
    private static XElement DrawingFill(string? color,double opacity=1)=>color is null?new XElement(A+"noFill"):new XElement(A+"solidFill",new XElement(A+"srgbClr",new XAttribute("val",color),opacity<1?new XElement(A+"alpha",new XAttribute("val",Math.Clamp((int)Math.Round(opacity*100000),0,100000))):null));
    private static XElement SlideParagraph(IReadOnlyList<OfficeWord> words,double scale,bool rtl)
    {
        var paragraph=new XElement(A+"p",new XElement(A+"pPr",new XAttribute("rtl",rtl?1:0),new XAttribute("algn",rtl?"r":"l"),new XElement(A+"spcBef",new XElement(A+"spcPts",new XAttribute("val",0))),new XElement(A+"spcAft",new XElement(A+"spcPts",new XAttribute("val",0)))));string previous="";
        foreach(var word in words)
        {
            var properties=new XElement(A+"rPr",new XAttribute("sz",Math.Clamp((int)Math.Round(word.Size*scale*100),100,40000)),new XAttribute("b",word.Bold?1:0),new XAttribute("i",word.Italic?1:0),new XAttribute("u",word.Underline?"sng":"none"),new XAttribute("strike",word.Strike?"sngStrike":"noStrike"),DrawingFill(word.Color),new XElement(A+"latin",new XAttribute("typeface",word.Font)),new XElement(A+"ea",new XAttribute("typeface",word.Font)),new XElement(A+"cs",new XAttribute("typeface",word.Font)));
            paragraph.Add(new XElement(A+"r",properties,new XElement(A+"t",WordSeparator(previous,word.Text)+word.Text)));previous=word.Text;
        }
        paragraph.Add(new XElement(A+"endParaRPr"));return paragraph;
    }
    private static XElement SlideTable(OfficeBlock block,OfficeBox target,double scale,int id)
    {
        var widths=ColumnWidths(block);var table=new XElement(A+"tbl",new XElement(A+"tblPr"),new XElement(A+"tblGrid",widths.Select(width=>new XElement(A+"gridCol",new XAttribute("w",Math.Max(1,Emu(width*scale)))))));
        for(var row=0;row<block.Rows;row++)
        {
            var rowHeight=block.Cells!.Where(cell=>cell.Row==row).Select(cell=>cell.Box.Height/Math.Max(1,cell.RowSpan)).DefaultIfEmpty(block.Box.Height/block.Rows).Max();var outputRow=new XElement(A+"tr",new XAttribute("h",Math.Max(1,Emu(rowHeight*scale))));
            for(var column=0;column<block.Columns;column++)
            {
                var cell=block.Cells!.FirstOrDefault(cell=>row>=cell.Row&&row<cell.Row+cell.RowSpan&&column>=cell.Column&&column<cell.Column+cell.ColumnSpan);var origin=cell is not null&&cell.Row==row&&cell.Column==column;
                var output=new XElement(A+"tc");if(cell is not null){if(origin&&cell.RowSpan>1)output.SetAttributeValue("rowSpan",cell.RowSpan);if(origin&&cell.ColumnSpan>1)output.SetAttributeValue("gridSpan",cell.ColumnSpan);if(column>cell.Column)output.SetAttributeValue("hMerge",1);if(row>cell.Row)output.SetAttributeValue("vMerge",1);}
                var words=origin?(IReadOnlyList<OfficeWord>)(cell!.Words.Count>0?cell.Words:[new OfficeWord(cell.Text,11,"Arial",false,false,"000000",false,false,null)]):[];
                output.Add(new XElement(A+"txBody",new XElement(A+"bodyPr"),new XElement(A+"lstStyle"),SlideParagraph(words,scale,Rtl(cell?.Text??""))));
                output.Add(new XElement(A+"tcPr",new XAttribute("marL",Emu(3)),new XAttribute("marR",Emu(3)),new XAttribute("marT",Emu(2)),new XAttribute("marB",Emu(2)),new[]{"lnL","lnR","lnT","lnB"}.Select(name=>new XElement(A+name,new XAttribute("w",6350),DrawingFill("B8C0CC"))),DrawingFill("FFFFFF")));outputRow.Add(output);
            }
            table.Add(outputRow);
        }
        return new XElement(P+"graphicFrame",new XElement(P+"nvGraphicFramePr",new XElement(P+"cNvPr",new XAttribute("id",id),new XAttribute("name","PDF table")),new XElement(P+"cNvGraphicFramePr"),new XElement(P+"nvPr")),Transform(P,target),new XElement(A+"graphic",new XElement(A+"graphicData",new XAttribute("uri","http://schemas.openxmlformats.org/drawingml/2006/table"),table)));
    }
}
