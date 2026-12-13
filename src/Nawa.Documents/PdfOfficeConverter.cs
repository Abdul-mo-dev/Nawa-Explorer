using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using MiPdf;
using MiPdf.Content;
using MiPdf.Graphics;
using MiPdf.Images;
using MiPdf.Text;
using SkiaSharp;

namespace Nawa.Documents;

public sealed record PdfOfficeConversion(byte[] Bytes, int PageCount, IReadOnlyList<string> Warnings);
internal sealed record OfficeBox(double X,double Y,double Width,double Height)
{
    public double Right=>X+Width; public double Bottom=>Y+Height;
    public bool Contains(double x,double y)=>x>=X-.5&&x<=Right+.5&&y>=Y-.5&&y<=Bottom+.5;
}
internal sealed record OfficeWord(string Text,double Size,string Font,bool Bold,bool Italic,string Color,bool Underline,bool Strike,string? Link);
internal sealed record OfficeCell(int Row,int Column,int RowSpan,int ColumnSpan,string Text,OfficeBox Box,IReadOnlyList<OfficeWord> Words);
internal sealed record OfficeBlock(string Kind,int Level,string Text,OfficeBox Box,IReadOnlyList<IReadOnlyList<OfficeWord>> Lines,IReadOnlyList<OfficeCell>? Cells=null,int Rows=0,int Columns=0);
internal sealed record OfficeImage(byte[] Png,OfficeBox Box,string Name);
internal sealed record OfficeVector(OfficeBox Box,XElement Geometry,string? Fill,string? Stroke,double StrokeWidth,double FillOpacity,double StrokeOpacity);
internal sealed record OfficePdfPage(int Number,double Width,double Height,List<OfficeBlock> Blocks,List<OfficeImage> Images,List<OfficeVector> Vectors);

/// <summary>PDF analysis and editable Office reconstruction, implemented directly in C#.</summary>
/// <remarks>Follows GenOffice's page/block/table/image conversion workflow. No Office, browser, Node or conversion process is launched.</remarks>
public static partial class PdfOfficeConverter
{
    private static readonly XNamespace W="http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace A="http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace P="http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace R=ArchivePackage.RelationshipIds;
    public static async Task<PdfOfficeConversion> ConvertAsync(byte[] pdf,string format,JsonObject? options=null,CancellationToken ct=default)
    {
        if(format is not ("docx" or "xlsx" or "pptx")) throw new ArgumentException("Choose Word (docx), Sheets (xlsx), or Slides (pptx).");
        options??=new(); var warnings=new List<string>();
        var pages=await Task.Run(()=>Analyze(pdf,warnings,ct),ct).ConfigureAwait(false);
        if(options.Flag("ocr"))
        {
            foreach(var page in pages)
            {
                ct.ThrowIfCancellationRequested();var analysis=PdfOcrExtraction.Analyze(pdf,page.Number);if(!analysis.NeedsOcr) continue;
                var supplement=await PdfOcrExtraction.RecognizeAdditionalAsync(pdf,page.Number,options.Text("language","auto"),ct).ConfigureAwait(false);
                foreach(var line in supplement.Result.Words.GroupBy(word=>word.Line))
                {
                    var words=line.ToArray();var left=words.Min(x=>x.X);var top=words.Min(x=>x.Y);var right=words.Max(x=>x.X+x.Width);var bottom=words.Max(x=>x.Y+x.Height);
                    var box=new OfficeBox(left*page.Width/supplement.Result.Width,top*page.Height/supplement.Result.Height,(right-left)*page.Width/supplement.Result.Width,(bottom-top)*page.Height/supplement.Result.Height);
                    var nativeWords=words.Select(word=>new OfficeWord(word.Text,Math.Clamp(box.Height*.8,4,96),"Arial",false,false,"000000",false,false,null)).ToArray();
                    page.Blocks.Add(new("ocr",0,string.Join(" ",words.Select(x=>x.Text)),box,[nativeWords]));
                }
                warnings.AddRange(supplement.Result.Warnings??[]);
            }
        }
        else if(pages.Any(x=>x.Blocks.All(b=>string.IsNullOrWhiteSpace(b.Text)))) warnings.Add("One or more pages contain no embedded text. Their images are retained; choose Windows OCR to obtain editable recognized text.");
        warnings.Add(format switch { "docx"=>"PDF text, inferred tables and pictures are reconstructed as editable Word content. Flow and page breaks can differ from the source PDF; vector artwork is retained as pictures. Review the converted document before sharing.","xlsx"=>"Each source page becomes a worksheet. Detected tables become cells with numeric values and merges; other text remains in reading order. PDF artwork is not a spreadsheet cell or formula.",_=>"Each source page becomes a slide with editable text, tables, vector paths and pictures. PDF transparency, clipping, blend effects and font substitution can differ; review the converted slides." });
        var output=await Task.Run(()=>format switch {"docx"=>BuildWord(pages,warnings,ct),"xlsx"=>BuildWorkbook(pages,ct),_=>BuildPresentation(pages,ct)},ct).ConfigureAwait(false);
        return new(output,pages.Count,warnings.Distinct(StringComparer.Ordinal).ToArray());
    }
    private static List<OfficePdfPage> Analyze(byte[] bytes,List<string> warnings,CancellationToken ct)
    {
        using var pdf=PdfDocument.Open(bytes);if(pdf.IsEncrypted) throw new DocumentOperationException("ENCRYPTED_DOCUMENT", "Encrypted PDFs are read-only. Convert an authorized, unencrypted copy.");if(pdf.PageCount is <1 or >500) throw new InvalidDataException("Convert between one and 500 PDF pages at a time.");
        var pages=new List<OfficePdfPage>();long totalImageBytes=0;
        for(var number=1;number<=pdf.PageCount;number++)
        {
            ct.ThrowIfCancellationRequested();var page=pdf.GetPage(number);var crop=PdfOcrExtraction.Bounds(page.CropBox);var rotation=((page.Rotation%360)+360)%360;
            var width=rotation is 90 or 270?crop.Height:crop.Width;var height=rotation is 90 or 270?crop.Width:crop.Height;
            OcrPoint Map(double x,double y)=>OcrGeometry.PdfToImagePoint(new(x,y),width,height,crop,rotation);
            OfficeBox Box(PdfRectangle rectangle)
            {
                var corners=new[]{Map(rectangle.Left,rectangle.Bottom),Map(rectangle.Right,rectangle.Top),Map(rectangle.Left,rectangle.Top),Map(rectangle.Right,rectangle.Bottom)};
                var left=corners.Min(x=>x.X);var top=corners.Min(x=>x.Y);return new(left,top,corners.Max(x=>x.X)-left,corners.Max(x=>x.Y)-top);
            }
            var textOptions=new TextExtractionOptions{Timeout=TimeSpan.FromSeconds(10),MaxGlyphs=200_000,DetectColumns=true,IncludeAnnotations=true,IncludeHiddenLayers=false,VisibleTextOnly=true};
            var layout=PdfLayoutAnalyzer.Analyze(page,textOptions);var letters=PdfTextExtractor.ExtractLetters(page,textOptions);
            var buckets=letters.GroupBy(l=>(int)Math.Floor(l.Bounds.Bottom/16)).ToDictionary(g=>g.Key,g=>g.ToArray());
            OfficeWord Word(TextWord word)
            {
                var key=(int)Math.Floor(word.Bounds.Bottom/16);var sample=Enumerable.Range(key-1,3).Where(buckets.ContainsKey).SelectMany(k=>buckets[k]).Where(l=>l.Bounds.Left>=word.Bounds.Left-1&&l.Bounds.Left<=word.Bounds.Right+1&&l.Bounds.Top>=word.Bounds.Bottom&&l.Bounds.Bottom<=word.Bounds.Top).FirstOrDefault();
                return new(word.Text,Math.Clamp(word.FontSize,1,400),CleanFont(word.FontName),word.IsBold,word.IsItalic,Hex(sample?.FillColor)??"000000",word.Decorations.HasFlag(TextDecorations.Underline),word.Decorations.HasFlag(TextDecorations.StrikeOut),SafeLink(word.Link));
            }
            var blocks=new List<OfficeBlock>();
            foreach(var block in layout.Blocks)
            {
                var lines=block.Lines.Select(line=>(IReadOnlyList<OfficeWord>)line.Words.Select(Word).ToArray()).ToArray();
                IReadOnlyList<OfficeCell>? cells=null;
                if(block.Table is { } table)
                {
                    var words=block.Lines.SelectMany(l=>l.Words).ToArray();
                    cells=table.Cells.Select(cell=>new OfficeCell(cell.Row,cell.Column,cell.RowSpan,cell.ColumnSpan,cell.Text,Box(cell.Bounds),words.Where(word=>word.Bounds.Left+word.Bounds.Width/2>=cell.Bounds.Left&&word.Bounds.Left+word.Bounds.Width/2<=cell.Bounds.Right&&word.Bounds.Bottom+word.Bounds.Height/2>=cell.Bounds.Bottom&&word.Bounds.Bottom+word.Bounds.Height/2<=cell.Bounds.Top).Select(Word).ToArray())).ToArray();
                }
                blocks.Add(new(block.Kind.ToString().ToLowerInvariant(),block.Level,block.Text,Box(block.Bounds),lines,cells,block.Table?.RowCount??0,block.Table?.ColumnCount??0));
            }
            var images=new List<OfficeImage>();
            foreach(var image in page.ExtractImages(new ImageExtractionOptions{Timeout=TimeSpan.FromSeconds(10),MaxImages=1024}))
            {
                ct.ThrowIfCancellationRequested();if(image.Width<1||image.Height<1)continue;
                if((long)image.Width*image.Height>64_000_000) throw new InvalidDataException("An embedded PDF image exceeds the 64 megapixel conversion budget.");
                var source=image.ToPng();if(source is null){warnings.Add($"Page {number}: an embedded image could not be decoded.");continue;}
                var box=Box(image.Bounds);if(box.Width<=0||box.Height<=0)continue;
                var tl=image.Transform.Transform(0,1);var tr=image.Transform.Transform(1,1);var bl=image.Transform.Transform(0,0);
                var picture=OrientImage(source,box,Map(tl.Item1,tl.Item2),Map(tr.Item1,tr.Item2),Map(bl.Item1,bl.Item2));
                totalImageBytes+=picture.Length;if(totalImageBytes>128L*1024*1024)throw new InvalidDataException("Converted pictures exceed the 128 MiB document budget. Convert fewer pages.");
                images.Add(new(picture,box,"PDF picture "+(images.Count+1)));
            }
            var vectors=new List<OfficeVector>();
            foreach(var path in PdfGraphicsExtractor.ExtractPaths(page,new PathExtractionOptions{Timeout=TimeSpan.FromSeconds(10),MaxSegments=100_000,IncludeHiddenLayers=false}))
            {
                var box=Box(path.Bounds);if(box.Width<.01&&box.Height<.01)continue;
                box=box with{Width=Math.Max(.01,box.Width),Height=Math.Max(.01,box.Height)};
                var drawing=new XElement(A+"path",new XAttribute("w",Emu(box.Width)),new XAttribute("h",Emu(box.Height)),new XAttribute("fill",path.IsFilled?"norm":"none"),new XAttribute("stroke",path.IsStroked?"1":"0"));
                XElement Point((double,double) point){var mapped=Map(point.Item1,point.Item2);return new(A+"pt",new XAttribute("x",Emu(mapped.X-box.X)),new XAttribute("y",Emu(mapped.Y-box.Y)));}
                foreach(var sub in path.Subpaths)foreach(var segment in sub.Segments)
                    drawing.Add(segment.Kind switch{PdfPathSegmentKind.MoveTo=>new XElement(A+"moveTo",Point(segment.Point)),PdfPathSegmentKind.LineTo=>new XElement(A+"lnTo",Point(segment.Point)),PdfPathSegmentKind.CurveTo=>new XElement(A+"cubicBezTo",Point(segment.Control1),Point(segment.Control2),Point(segment.Point)),_=>new XElement(A+"close")});
                var geometry=new XElement(A+"custGeom",new XElement(A+"avLst"),new XElement(A+"gdLst"),new XElement(A+"ahLst"),new XElement(A+"cxnLst"),new XElement(A+"rect",new XAttribute("l","0"),new XAttribute("t","0"),new XAttribute("r","w"),new XAttribute("b","h")),new XElement(A+"pathLst",drawing));
                vectors.Add(new(box,geometry,Hex(path.FillColor),Hex(path.StrokeColor),path.LineWidth,path.FillOpacity,path.StrokeOpacity));
            }
            if(rotation!=0)warnings.Add($"Page {number}: source page rotation was normalized into the Office geometry.");
            pages.Add(new(number,width,height,blocks,images,vectors));
        }
        return pages;
    }
    private static byte[] OrientImage(byte[] png,OfficeBox box,OcrPoint tl,OcrPoint tr,OcrPoint bl)
    {
        using var source=SKBitmap.Decode(png)??throw new InvalidDataException("The decoded PDF image is invalid.");var scale=Math.Min(2,4096/Math.Max(box.Width,box.Height));
        using var target=new SKBitmap(Math.Max(1,(int)Math.Ceiling(box.Width*scale)),Math.Max(1,(int)Math.Ceiling(box.Height*scale)),SKColorType.Bgra8888,SKAlphaType.Premul);using var canvas=new SKCanvas(target);canvas.Clear(SKColors.Transparent);
        canvas.SetMatrix(new SKMatrix((float)((tr.X-tl.X)*scale/source.Width),(float)((bl.X-tl.X)*scale/source.Height),(float)((tl.X-box.X)*scale),(float)((tr.Y-tl.Y)*scale/source.Width),(float)((bl.Y-tl.Y)*scale/source.Height),(float)((tl.Y-box.Y)*scale),0,0,1));canvas.DrawBitmap(source,0,0);
        using var image=SKImage.FromBitmap(target);using var encoded=image.Encode(SKEncodedImageFormat.Png,100);return encoded.ToArray();
    }
    private static long Emu(double points)=>(long)Math.Round(points*12700);
    private static long Twips(double points)=>(long)Math.Round(points*20);
    private static string CleanFont(string? name)
    {var value=name??"Arial";if(value.Length>7&&value[6]=='+')value=value[7..];return value.Length is >0 and <=128?value:"Arial";}
    private static string? SafeLink(string? value)=>Uri.TryCreate(value,UriKind.Absolute,out var uri)&&uri.Scheme is "https" or "http" or "mailto"?value:null;
    private static string? Hex(PdfColor? color)
    {
        if(color is not { } c)return null;double red,green,blue;
        if(c.ColorSpace==PdfColorSpace.Gray)red=green=blue=c.C1;
        else if(c.ColorSpace==PdfColorSpace.Cmyk){red=(1-c.C1)*(1-c.C4);green=(1-c.C2)*(1-c.C4);blue=(1-c.C3)*(1-c.C4);}
        else{red=c.C1;green=c.C2;blue=c.C3;}
        return ((byte)Math.Clamp(Math.Round(red*255),0,255)).ToString("X2")+((byte)Math.Clamp(Math.Round(green*255),0,255)).ToString("X2")+((byte)Math.Clamp(Math.Round(blue*255),0,255)).ToString("X2");
    }
    private static bool Rtl(string text)
    {foreach(var rune in text.EnumerateRunes()){if(rune.Value is >=0x590 and <=0x8ff or >=0xfb1d and <=0xfdff or >=0xfe70 and <=0xfeff)return true;if(Rune.IsLetter(rune))return false;}return false;}
    private static bool Cjk(char value)=>value is >= '\u3000' and <= '\u9fff' or >= '\uac00' and <= '\ud7ff';
    private static string WordSeparator(string left,string right)=>left.Length==0||right.Length==0||char.IsWhiteSpace(left[^1])||char.IsWhiteSpace(right[0])||Cjk(left[^1])&&Cjk(right[0])?"":" ";
}
