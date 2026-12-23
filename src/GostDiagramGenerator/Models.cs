namespace GostDiagramGenerator;

public readonly record struct Pt(double X, double Y);

public readonly record struct RectBox(double X, double Y, double W, double H)
{
    public double Left => X;
    public double Top => Y;
    public double Right => X + W;
    public double Bottom => Y + H;
    public double CenterX => X + W / 2.0;
    public double CenterY => Y + H / 2.0;

    public RectBox Inflate(double margin) =>
        new(X - margin, Y - margin, W + 2 * margin, H + 2 * margin);

    public bool Intersects(RectBox o) =>
        Left < o.Right && Right > o.Left && Top < o.Bottom && Bottom > o.Top;

    public bool Contains(Pt p) =>
        p.X >= Left && p.X <= Right && p.Y >= Top && p.Y <= Bottom;
}

public sealed class UmlBox
{
    public required string Id { get; init; }
    public string? Stereotype { get; init; }
    public required string Name { get; init; }
    public bool IsAbstract { get; init; }
    public bool IsEnum { get; init; }
    public List<string> Attributes { get; init; } = new();
    public List<string> Methods { get; init; } = new();

    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
    public double HeaderH { get; set; }
    public double AttrH { get; set; }
    public double MethH { get; set; }
    public bool ShowAttrSection { get; set; }
    public bool ShowMethSection { get; set; }
    public double FontSize { get; set; } = 13.0;
    public double LineHeight { get; set; } = 16.5;

    public RectBox Bounds => new(X, Y, W, H);
    public double Top => Y;
    public double Bottom => Y + H;
    public double Left => X;
    public double Right => X + W;
    public double CenterX => X + W / 2.0;
    public double CenterY => Y + H / 2.0;
}

public sealed class UseCaseEllipse
{
    public required string Id { get; init; }
    public required string Text { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double W { get; init; }
    public double H { get; init; }
    public double FontSize { get; init; } = 15.28;
    public RectBox Bounds => new(X, Y, W, H);
    public double Left => X;
    public double Right => X + W;
    public double CenterY => Y + H / 2.0;
}

public sealed class ActorNode
{
    public required string Id { get; init; }
    public required string[] LabelLines { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double W { get; init; } = 36;
    public double H { get; init; } = 72;
    public double FontSize { get; init; } = 15.28;
    public RectBox FigureBounds => new(X, Y, W, H);
    public double CenterX => X + W / 2.0;
    public double CenterY => Y + H / 2.0;
}

public sealed class SystemBoundary
{
    public required string Title { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double W { get; init; }
    public double H { get; init; }
    public RectBox Bounds => new(X, Y, W, H);
}

public enum ArrowKind
{
    None,
    Open,
    HollowTriangle,
    FilledDiamond,
    HollowDiamond
}

public sealed class EdgeLabel
{
    public required string Text { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double W { get; init; }
    public double H { get; init; }
    public double FontSize { get; init; } = 13.0;
    public string Align { get; init; } = "center";
    public bool OpaqueBg { get; init; } = true;
    public RectBox Bounds => new(X, Y, W, H);
}

public sealed class DiagramEdge
{
    public required string Id { get; init; }
    public required List<Pt> Points { get; init; }
    public bool Dashed { get; init; }
    public double StrokeWidth { get; init; } = 1.25;
    public ArrowKind StartArrow { get; init; } = ArrowKind.None;
    public ArrowKind EndArrow { get; init; } = ArrowKind.None;
    public double ArrowSize { get; init; } = 11.0;
    public string? IgnoreStartNodeId { get; init; }
    public string? IgnoreEndNodeId { get; init; }
    public List<EdgeLabel> Labels { get; init; } = new();
    public bool AllowBoundaryCross { get; init; }
    public bool IsBus { get; init; }
}

public sealed class FreeLabel
{
    public required string Id { get; init; }
    public required string Text { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double W { get; init; }
    public double H { get; init; }
    public double FontSize { get; init; } = 15.28;
    public string Align { get; init; } = "left";
    public bool Bold { get; init; }
    public bool OpaqueBg { get; init; }
    public RectBox Bounds => new(X, Y, W, H);
}

public sealed class SheetSpec
{
    public required string SheetKey { get; init; }
    public required string TemplateDiagramId { get; init; }
    public required string TabName { get; init; }
    public double PageWidth { get; init; } = 1654;
    public double PageHeight { get; init; } = 1170;
    public double PageWidthMm { get; init; } = 420;
    public double PageHeightMm { get; init; } = 297;
    public bool IsForm1 { get; init; }
    public bool IsVedomost { get; init; }
    public Dictionary<string, (string Value, double? ForceX, double? ForceW)> TextOverrides { get; init; } = new();

    public SystemBoundary? Boundary { get; set; }
    public List<ActorNode> Actors { get; init; } = new();
    public List<UseCaseEllipse> UseCases { get; init; } = new();
    public List<UmlBox> Boxes { get; init; } = new();
    public List<DiagramEdge> Edges { get; init; } = new();
    public List<FreeLabel> FreeLabels { get; init; } = new();
    public List<RectBox> ForbiddenZones { get; init; } = new();
    public RectBox SafeFrame { get; set; } = new(86, 27, 1541, 1116);
}
