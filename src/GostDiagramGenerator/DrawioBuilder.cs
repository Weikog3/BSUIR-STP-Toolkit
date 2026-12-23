using System.Globalization;
using System.Xml.Linq;

namespace GostDiagramGenerator;

public static class DrawioBuilder
{
    private const string FontFamily = "ISOCPEUR,GOST type B,Arial";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static string F(double v) => v.ToString("0.##", Inv);

    public static XElement BuildDiagramElement(XDocument templateDoc, SheetSpec sheet)
    {
        var srcDiagram = templateDoc.Root!
            .Elements("diagram")
            .First(d => (string?)d.Attribute("id") == sheet.TemplateDiagramId);

        var diagram = new XElement(srcDiagram);
        diagram.SetAttributeValue("id", sheet.SheetKey);
        diagram.SetAttributeValue("name", sheet.TabName);

        var root = diagram.Descendants("root").First();

        // 1. Apply exact text overrides to existing template cells without altering lines or styles
        foreach (var (cellId, (newVal, forceX, forceW)) in sheet.TextOverrides)
        {
            var cell = root.Elements("mxCell").FirstOrDefault(c => (string?)c.Attribute("id") == cellId);
            if (cell == null)
                throw new InvalidOperationException($"Template cell '{cellId}' not found on diagram '{sheet.TemplateDiagramId}'");

            cell.SetAttributeValue("value", newVal);
            if (forceX.HasValue || forceW.HasValue)
            {
                var geo = cell.Element("mxGeometry");
                if (geo != null)
                {
                    if (forceX.HasValue) geo.SetAttributeValue("x", F(forceX.Value));
                    if (forceW.HasValue) geo.SetAttributeValue("width", F(forceW.Value));
                }
            }
        }

        if (sheet.IsVedomost)
            return diagram;

        // 2. Append system boundary (if ДВИ)
        if (sheet.Boundary is { } bnd)
        {
            root.Add(new XElement("mxCell",
                new XAttribute("id", "diag_boundary"),
                new XAttribute("value", ""),
                new XAttribute("style", "rounded=0;whiteSpace=wrap;html=0;fillColor=none;strokeColor=#000000;strokeWidth=1.5;"),
                new XAttribute("vertex", "1"),
                new XAttribute("parent", "1"),
                new XElement("mxGeometry",
                    new XAttribute("x", F(bnd.X)),
                    new XAttribute("y", F(bnd.Y)),
                    new XAttribute("width", F(bnd.W)),
                    new XAttribute("height", F(bnd.H)),
                    new XAttribute("as", "geometry"))));

            root.Add(new XElement("mxCell",
                new XAttribute("id", "diag_boundary_title"),
                new XAttribute("value", bnd.Title),
                new XAttribute("style", $"text;html=0;whiteSpace=nowrap;align=left;verticalAlign=top;spacing=0;fontFamily={FontFamily};fontSize=19;fontStyle=1;fontColor=#000000;"),
                new XAttribute("vertex", "1"),
                new XAttribute("parent", "1"),
                new XElement("mxGeometry",
                    new XAttribute("x", F(bnd.X + 16)),
                    new XAttribute("y", F(bnd.Y + 10)),
                    new XAttribute("width", F(320)),
                    new XAttribute("height", F(28)),
                    new XAttribute("as", "geometry"))));
        }

        // 3. Append UML boxes (classes, interfaces, enumerations)
        foreach (var box in sheet.Boxes)
        {
            // Outer white rectangle
            root.Add(new XElement("mxCell",
                new XAttribute("id", box.Id),
                new XAttribute("value", ""),
                new XAttribute("style", "rounded=0;whiteSpace=wrap;html=0;fillColor=#FFFFFF;strokeColor=#000000;strokeWidth=1.38;"),
                new XAttribute("vertex", "1"),
                new XAttribute("parent", "1"),
                new XElement("mxGeometry",
                    new XAttribute("x", F(box.X)),
                    new XAttribute("y", F(box.Y)),
                    new XAttribute("width", F(box.W)),
                    new XAttribute("height", F(box.H)),
                    new XAttribute("as", "geometry"))));

            double headerFont = box.FontSize + 1.0;
            bool hasStereo = !string.IsNullOrEmpty(box.Stereotype);
            // Header text (NO italic! fontStyle=1 bold only for class name)
            if (hasStereo)
            {
                root.Add(CreateTextCell(
                    $"{box.Id}_st",
                    box.Stereotype!,
                    box.X + 4, box.Y + 4, box.W - 8, headerFont * 1.15,
                    box.FontSize - 0.5, "center", "middle", bold: false));
                root.Add(CreateTextCell(
                    $"{box.Id}_nm",
                    box.Name,
                    box.X + 4, box.Y + 4 + headerFont * 1.05, box.W - 8, headerFont * 1.25,
                    headerFont, "center", "middle", bold: true));
            }
            else
            {
                root.Add(CreateTextCell(
                    $"{box.Id}_nm",
                    box.Name,
                    box.X + 4, box.Y + 2, box.W - 8, box.HeaderH - 4,
                    headerFont, "center", "middle", bold: true));
            }

            double curY = box.Y + box.HeaderH;

            if (box.ShowAttrSection)
            {
                root.Add(CreateLineCell($"{box.Id}_d1", box.X, curY, box.X + box.W, curY, 1.15));
                for (int i = 0; i < box.Attributes.Count; i++)
                {
                    root.Add(CreateTextCell(
                        $"{box.Id}_a{i}",
                        box.Attributes[i],
                        box.X + 9, curY + 4 + i * box.LineHeight, box.W - 14, box.LineHeight,
                        box.FontSize, "left", "middle", bold: false));
                }
                curY += box.AttrH;
            }

            if (box.ShowMethSection)
            {
                root.Add(CreateLineCell($"{box.Id}_d2", box.X, curY, box.X + box.W, curY, 1.15));
                for (int i = 0; i < box.Methods.Count; i++)
                {
                    root.Add(CreateTextCell(
                        $"{box.Id}_m{i}",
                        box.Methods[i],
                        box.X + 9, curY + 4 + i * box.LineHeight, box.W - 14, box.LineHeight,
                        box.FontSize, "left", "middle", bold: false));
                }
            }
        }

        // 4. Append Use Case ellipses
        foreach (var uc in sheet.UseCases)
        {
            root.Add(new XElement("mxCell",
                new XAttribute("id", uc.Id),
                new XAttribute("value", uc.Text),
                new XAttribute("style", $"ellipse;whiteSpace=wrap;html=0;fillColor=#FFFFFF;strokeColor=#000000;strokeWidth=1.38;fontFamily={FontFamily};fontSize={F(uc.FontSize)};fontColor=#000000;align=center;verticalAlign=middle;spacing=2;"),
                new XAttribute("vertex", "1"),
                new XAttribute("parent", "1"),
                new XElement("mxGeometry",
                    new XAttribute("x", F(uc.X)),
                    new XAttribute("y", F(uc.Y)),
                    new XAttribute("width", F(uc.W)),
                    new XAttribute("height", F(uc.H)),
                    new XAttribute("as", "geometry"))));
        }

        // 5. Append Actors
        foreach (var act in sheet.Actors)
        {
            string label = string.Join("\n", act.LabelLines);
            root.Add(new XElement("mxCell",
                new XAttribute("id", act.Id),
                new XAttribute("value", label),
                new XAttribute("style", $"shape=umlActor;verticalLabelPosition=bottom;verticalAlign=top;html=0;outlineConnect=0;fillColor=#FFFFFF;strokeColor=#000000;strokeWidth=1.5;fontFamily={FontFamily};fontSize={F(act.FontSize)};fontColor=#000000;spacingTop=4;"),
                new XAttribute("vertex", "1"),
                new XAttribute("parent", "1"),
                new XElement("mxGeometry",
                    new XAttribute("x", F(act.X)),
                    new XAttribute("y", F(act.Y)),
                    new XAttribute("width", F(act.W)),
                    new XAttribute("height", F(act.H)),
                    new XAttribute("as", "geometry"))));
        }

        // 6. Append Edges
        foreach (var e in sheet.Edges)
        {
            if (e.Points.Count < 2) continue;
            string style = BuildEdgeStyle(e);
            var geo = new XElement("mxGeometry", new XAttribute("relative", "1"), new XAttribute("as", "geometry"),
                new XElement("mxPoint", new XAttribute("x", F(e.Points[0].X)), new XAttribute("y", F(e.Points[0].Y)), new XAttribute("as", "sourcePoint")),
                new XElement("mxPoint", new XAttribute("x", F(e.Points[^1].X)), new XAttribute("y", F(e.Points[^1].Y)), new XAttribute("as", "targetPoint")));

            if (e.Points.Count > 2)
            {
                var arr = new XElement("Array", new XAttribute("as", "points"));
                for (int i = 1; i < e.Points.Count - 1; i++)
                    arr.Add(new XElement("mxPoint", new XAttribute("x", F(e.Points[i].X)), new XAttribute("y", F(e.Points[i].Y))));
                geo.Add(arr);
            }

            root.Add(new XElement("mxCell",
                new XAttribute("id", e.Id),
                new XAttribute("style", style),
                new XAttribute("edge", "1"),
                new XAttribute("parent", "1"),
                geo));

            for (int li = 0; li < e.Labels.Count; li++)
            {
                var lb = e.Labels[li];
                string bg = lb.OpaqueBg ? "fillColor=#FFFFFF;" : "fillColor=none;";
                root.Add(new XElement("mxCell",
                    new XAttribute("id", $"{e.Id}_lbl{li}"),
                    new XAttribute("value", lb.Text),
                    new XAttribute("style", $"text;html=0;whiteSpace=nowrap;align={lb.Align};verticalAlign=middle;spacing=0;{bg}strokeColor=none;fontFamily={FontFamily};fontSize={F(lb.FontSize)};fontColor=#000000;"),
                    new XAttribute("vertex", "1"),
                    new XAttribute("parent", "1"),
                    new XElement("mxGeometry",
                        new XAttribute("x", F(lb.X)),
                        new XAttribute("y", F(lb.Y)),
                        new XAttribute("width", F(lb.W)),
                        new XAttribute("height", F(lb.H)),
                        new XAttribute("as", "geometry"))));
            }
        }

        // 7. Append Free Labels
        foreach (var fl in sheet.FreeLabels)
        {
            string bg = fl.OpaqueBg ? "fillColor=#FFFFFF;" : "fillColor=none;";
            string bold = fl.Bold ? "fontStyle=1;" : "";
            root.Add(new XElement("mxCell",
                new XAttribute("id", fl.Id),
                new XAttribute("value", fl.Text),
                new XAttribute("style", $"text;html=0;whiteSpace=nowrap;align={fl.Align};verticalAlign=middle;spacing=0;{bg}strokeColor=none;fontFamily={FontFamily};fontSize={F(fl.FontSize)};{bold}fontColor=#000000;"),
                new XAttribute("vertex", "1"),
                new XAttribute("parent", "1"),
                new XElement("mxGeometry",
                    new XAttribute("x", F(fl.X)),
                    new XAttribute("y", F(fl.Y)),
                    new XAttribute("width", F(fl.W)),
                    new XAttribute("height", F(fl.H)),
                    new XAttribute("as", "geometry"))));
        }

        return diagram;
    }

    private static string BuildEdgeStyle(DiagramEdge e)
    {
        var parts = new List<string>
        {
            "html=1",
            "rounded=0",
            "strokeColor=#000000",
            $"strokeWidth={F(e.StrokeWidth)}",
            "noEdgeStyle=1"
        };

        if (e.Dashed)
            parts.Add("dashed=1;dashPattern=8 5");

        parts.Add(ArrowToStyle("start", e.StartArrow, e.ArrowSize));
        parts.Add(ArrowToStyle("end", e.EndArrow, e.ArrowSize));
        return string.Join(";", parts.Where(p => !string.IsNullOrEmpty(p))) + ";";
    }

    private static string ArrowToStyle(string prefix, ArrowKind kind, double size) => kind switch
    {
        ArrowKind.None => $"{prefix}Arrow=none",
        ArrowKind.Open => $"{prefix}Arrow=open;{prefix}Fill=0;{prefix}Size={F(size)}",
        ArrowKind.HollowTriangle => $"{prefix}Arrow=block;{prefix}Fill=0;{prefix}Size={F(size)}",
        ArrowKind.FilledDiamond => $"{prefix}Arrow=diamondThin;{prefix}Fill=1;{prefix}Size={F(size + 3)}",
        ArrowKind.HollowDiamond => $"{prefix}Arrow=diamondThin;{prefix}Fill=0;{prefix}Size={F(size + 3)}",
        _ => $"{prefix}Arrow=none"
    };

    private static XElement CreateLineCell(string id, double x1, double y1, double x2, double y2, double sw) =>
        new("mxCell",
            new XAttribute("id", id),
            new XAttribute("style", $"endArrow=none;html=1;rounded=0;strokeColor=#000000;strokeWidth={F(sw)};"),
            new XAttribute("edge", "1"),
            new XAttribute("parent", "1"),
            new XElement("mxGeometry", new XAttribute("relative", "1"), new XAttribute("as", "geometry"),
                new XElement("mxPoint", new XAttribute("x", F(x1)), new XAttribute("y", F(y1)), new XAttribute("as", "sourcePoint")),
                new XElement("mxPoint", new XAttribute("x", F(x2)), new XAttribute("y", F(y2)), new XAttribute("as", "targetPoint"))));

    private static XElement CreateTextCell(string id, string text, double x, double y, double w, double h,
        double fontSize, string align, string vAlign, bool bold)
    {
        string style = $"text;html=0;whiteSpace=nowrap;align={align};verticalAlign={vAlign};spacing=0;fontFamily={FontFamily};fontSize={F(fontSize)};fontColor=#000000;" +
                       (bold ? "fontStyle=1;" : "");
        return new XElement("mxCell",
            new XAttribute("id", id),
            new XAttribute("value", text),
            new XAttribute("style", style),
            new XAttribute("vertex", "1"),
            new XAttribute("parent", "1"),
            new XElement("mxGeometry",
                new XAttribute("x", F(x)),
                new XAttribute("y", F(y)),
                new XAttribute("width", F(w)),
                new XAttribute("height", F(h)),
                new XAttribute("as", "geometry")));
    }
}
