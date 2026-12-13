using System.Globalization;
using System.Text.RegularExpressions;
using ClosedXML.Excel;

namespace Nawa.Documents;

public static partial class PdfOfficeConverter
{
    private static byte[] BuildWorkbook(IReadOnlyList<OfficePdfPage> pages,CancellationToken ct)
    {
        using var workbook=new XLWorkbook();
        foreach(var page in pages)
        {
            ct.ThrowIfCancellationRequested();var sheet=workbook.AddWorksheet("Page "+page.Number);var row=1;
            var pageColumns = Math.Max(1, page.Blocks.Select(block => block.Columns).DefaultIfEmpty(1).Max());
            foreach(var block in page.Blocks)
            {
                if(block.Cells is not null&&block.Rows>0&&block.Columns>0)
                {
                    var widths=ColumnWidths(block);for(var c=0;c<widths.Length;c++)sheet.Column(c+1).Width=Math.Max(sheet.Column(c+1).Width,Math.Clamp((widths[c]*4/3-5)/7,2,100));
                    foreach(var cell in block.Cells)
                    {
                        var target=sheet.Cell(row+cell.Row,cell.Column+1);SetConvertedValue(target,cell.Text);var style=cell.Words.FirstOrDefault();
                        if(style is not null){target.Style.Font.FontName=style.Font;target.Style.Font.FontSize=Math.Clamp(style.Size,1,200);target.Style.Font.Bold=style.Bold;target.Style.Font.Italic=style.Italic;target.Style.Font.FontColor=XLColor.FromHtml("#"+style.Color);}
                        target.Style.Alignment.WrapText=true;target.Style.Alignment.Vertical=XLAlignmentVerticalValues.Center;
                        var range=sheet.Range(row+cell.Row,cell.Column+1,row+cell.Row+cell.RowSpan-1,cell.Column+cell.ColumnSpan);
                        if(cell.RowSpan>1||cell.ColumnSpan>1)range.Merge();range.Style.Border.OutsideBorder=XLBorderStyleValues.Thin;range.Style.Border.OutsideBorderColor=XLColor.FromHtml("#B8C0CC");
                        sheet.Row(row+cell.Row).Height=Math.Clamp(Math.Max(sheet.Row(row+cell.Row).Height,cell.Box.Height/Math.Max(1,cell.RowSpan)),12,409);
                    }
                    row+=block.Rows+1;
                }
                else
                {
                    var currentRow=row++;var cell=sheet.Cell(currentRow,1);cell.Value=block.Text;cell.Style.Alignment.WrapText=true;cell.Style.Font.Bold=block.Kind=="heading";
                    cell.Style.Alignment.Vertical=XLAlignmentVerticalValues.Center;
                    if(pageColumns>1)sheet.Range(currentRow,1,currentRow,pageColumns).Merge();
                    cell.Style.Font.FontSize=Math.Clamp(block.Lines.SelectMany(line=>line).Select(word=>word.Size).DefaultIfEmpty(11).Max(),1,100);
                    sheet.Column(1).Width=Math.Max(sheet.Column(1).Width,Math.Min(100,(block.Box.Width*4/3-5)/7/pageColumns));
                    sheet.Row(currentRow).Height=Math.Clamp(Math.Max(block.Box.Height+6,cell.Style.Font.FontSize*1.35*Math.Max(1,block.Lines.Count)+4),15,409);
                }
            }
            if(page.Images.Count>0)
            {
                row+=1;
                foreach(var image in page.Images)
                {
                    using var stream=new MemoryStream(image.Png,false);var picture=sheet.AddPicture(stream).MoveTo(sheet.Cell(row,1));var fit=Math.Min(1,900/(image.Box.Width*4/3));picture.WithSize(Math.Max(1,(int)(image.Box.Width*4/3*fit)),Math.Max(1,(int)(image.Box.Height*4/3*fit)));row+=Math.Max(2,(int)Math.Ceiling(image.Box.Height*fit/15)+1);
                }
            }
            sheet.PageSetup.PagesWide=1;sheet.PageSetup.PagesTall=0;sheet.PageSetup.PageOrientation=page.Width>page.Height?XLPageOrientation.Landscape:XLPageOrientation.Portrait;
        }
        using var output=new MemoryStream();workbook.SaveAs(output);return output.ToArray();
    }
    internal static void SetConvertedValue(IXLCell cell,string text)
    {
        var value=text.Trim();var percentage=value.EndsWith('%');var candidate=percentage?value[..^1].TrimEnd():value;
        var parentheses=candidate.StartsWith('(')&&candidate.EndsWith(')');if(parentheses)candidate="-"+candidate[1..^1];
        // Identifiers with leading zeroes, ambiguous separators and >15 significant digits remain text.
        var pattern=@"^[+-]?(?:0|[1-9][0-9]*|[1-9][0-9]{0,2}(?:,[0-9]{3})+)(?:\.[0-9]+)?$";
        if(Regex.IsMatch(candidate,pattern,RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100))&&candidate.Count(char.IsDigit)<=15&&double.TryParse(candidate,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint|NumberStyles.AllowThousands,CultureInfo.InvariantCulture,out var number)&&double.IsFinite(number))
        {cell.Value=percentage?number/100:number;if(percentage)cell.Style.NumberFormat.Format="0.00%";}
        else cell.Value=text;
    }
}
