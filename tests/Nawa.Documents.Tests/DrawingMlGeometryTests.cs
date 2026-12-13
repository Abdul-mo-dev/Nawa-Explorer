using System.Xml.Linq;
using Nawa.Documents;
using SkiaSharp;

namespace Nawa.Documents.Tests;

public sealed class DrawingMlGeometryTests
{
    private static readonly XNamespace A="http://schemas.openxmlformats.org/drawingml/2006/main";
    public static IEnumerable<object[]> Presets()=>DrawingMlGeometry.PresetNames.Select(name=>new object[]{name});
    [Theory,MemberData(nameof(Presets))]
    public void EveryNormativePresetProducesFiniteNativePathsAtWideTallAndSquareSizes(string name)
    {
        foreach(var (w,h) in new[]{(160d,80d),(80d,160d),(100d,100d)})
        {
            var paths=DrawingMlGeometry.Read(new XElement(A+"prstGeom",new XAttribute("prst",name)),w,h);
            Assert.NotEmpty(paths);
            foreach(var item in paths)
            {
                using var path=SKPath.ParseSvgPathData(item!["data"]!.GetValue<string>());Assert.NotNull(path);
                var bounds=path.Bounds;Assert.True(float.IsFinite(bounds.Left+bounds.Top+bounds.Right+bounds.Bottom),name);
            }
        }
    }
    [Fact] public void EllipseRaysRoundTripWithCorrectNoncircularExtent()
    {
        var paths=DrawingMlGeometry.Read(new XElement(A+"prstGeom",new XAttribute("prst","ellipse")),200,80);
        using var path=SKPath.ParseSvgPathData(paths[0]!["data"]!.GetValue<string>());
        Assert.InRange(path.Bounds.Left,-.01,.01);Assert.InRange(path.Bounds.Top,-.01,.01);Assert.InRange(path.Bounds.Right,199.99,200.01);Assert.InRange(path.Bounds.Bottom,79.99,80.01);
    }
    [Fact] public void AdjustmentChangesPathAndCustomGuidesRetainQuadraticAndCubicCurves()
    {
        var original=new XElement(A+"prstGeom",new XAttribute("prst","roundRect"));var adjusted=new XElement(original);adjusted.Add(new XElement(A+"avLst",new XElement(A+"gd",new XAttribute("name","adj"),new XAttribute("fmla","val 50000"))));
        Assert.NotEqual(DrawingMlGeometry.Read(original,100,60).ToJsonString(),DrawingMlGeometry.Read(adjusted,100,60).ToJsonString());
        var custom=XElement.Parse("""<a:custGeom xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"><a:avLst/><a:gdLst><a:gd name="mid" fmla="*/ w 1 2"/></a:gdLst><a:pathLst><a:path w="100" h="100" fill="none"><a:moveTo><a:pt x="0" y="0"/></a:moveTo><a:quadBezTo><a:pt x="mid" y="0"/><a:pt x="100" y="100"/></a:quadBezTo><a:cubicBezTo><a:pt x="80" y="80"/><a:pt x="20" y="80"/><a:pt x="0" y="0"/></a:cubicBezTo><a:close/></a:path></a:pathLst></a:custGeom>""");
        var path=DrawingMlGeometry.Read(custom,100,100).Single()!;Assert.Contains("Q50",path["data"]!.GetValue<string>());Assert.Contains("C80",path["data"]!.GetValue<string>());Assert.Equal("none",path["fill"]!.GetValue<string>());
    }
    [Fact] public void UnknownPresetAndNonfiniteCoordinatesAreReportedInsteadOfRectangleFallback()
    {
        Assert.Throws<NotSupportedException>(()=>DrawingMlGeometry.Read(new XElement(A+"prstGeom",new XAttribute("prst","made-up-shape")),100,100));
        Assert.Throws<ArgumentException>(()=>DrawingMlGeometry.Read(new XElement(A+"prstGeom",new XAttribute("prst","rect")),double.NaN,100));
    }
}
