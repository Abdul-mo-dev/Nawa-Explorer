using System.Text.Json.Nodes;
using System.Xml.Linq;
namespace Nawa.Documents;
internal sealed partial class PresentationDocumentFormat
{
    private static XDocument CreateChart(JsonObject args) => OfficeChartWriter.Create(args);
}
