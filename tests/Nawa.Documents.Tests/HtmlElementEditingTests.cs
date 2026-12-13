namespace Nawa.Documents.Tests;

public sealed class HtmlElementEditingTests
{
    [Fact]
    public void SelectedElementEditPreservesSurroundingCssScriptsAndExactSiblingMarkup()
    {
        const string source = "<!DOCTYPE html>\r\n<html><head><style>.card{color:red}</style><script>let x = '<a>';</script></head><body><section class='card'><h1>Same</h1><p data-keep='exact'>Same</p></section></body></html>";
        var heading = Assert.Single(HtmlElementEditing.Read(source), item => item.Tag == "h1");
        var result = HtmlElementEditing.SetInnerHtml(source, heading, "New <em>title</em>");
        Assert.Equal(source.Replace("<h1>Same</h1>", "<h1>New <em>title</em></h1>", StringComparison.Ordinal), result);
        Assert.Contains("<p data-keep='exact'>Same</p>", result);
    }
    [Fact]
    public void StylesAndSiblingInsertionAreBoundToOneCurrentElement()
    {
        const string source = "<div id='main'><p>First</p><p>Second</p></div>";
        var first = HtmlElementEditing.Read(source).First(item => item.Tag == "p");
        var updated = HtmlElementEditing.SetStyle(source, first, "font-size: 20px; color: #123456");
        Assert.Contains("<p style=\"font-size: 20px; color: #123456\">First</p><p>Second</p>", updated);
        Assert.Equal("<div id='main'><p>First</p><hr><p>Second</p></div>", HtmlElementEditing.InsertAfter(source, first, "<hr>"));
        Assert.Throws<InvalidOperationException>(() => HtmlElementEditing.SetInnerHtml("prefix" + source, first, "Wrong"));
    }
}
