using System.Globalization;
using System.Net;
using System.Text;
using System.Xml.Linq;

namespace GostDiagramGenerator;

public static class SvgRenderer
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static string F(double v) => v.ToString("0.##", Inv);
    private static string Esc(string s) => WebUtility.HtmlEncode(s);

    public static string BuildSinglePageHtml(XElement diagram, double pageWidthMm, double pageHeightMm, string fontFilePath)
    {
        return BuildMultiPageHtml([(diagram, pageWidthMm, pageHeightMm)], fontFilePath);
    }

    public static string BuildMultiPageHtml(IReadOnlyList<(XElement Diagram, double WidthMm, double HeightMm)> pages, string fontFilePath)
    {
        string fontUrl = new Uri(fontFilePath).AbsoluteUri;
        double wMm = pages[0].WidthMm;
        double hMm = pages[0].HeightMm;

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"ru\"><head><meta charset=\"utf-8\">");
        sb.AppendLine("<style>");
        sb.AppendLine($"@font-face {{ font-family: 'ISOCPEUR'; src: url('{fontUrl}') format('truetype'); font-weight: 400; font-style: normal; }}");
        sb.AppendLine($"@font-face {{ font-family: 'ISOCPEUR'; src: url('{fontUrl}') format('truetype'); font-weight: 700; font-style: normal; }}");
        sb.AppendLine($"@page {{ size: {F(wMm)}mm {F(hMm)}mm; margin: 0; }}");
        sb.AppendLine("html, body { margin: 0; padding: 0; background: #FFFFFF; -webkit-print-color-adjust: exact; print-color-adjust: exact; }");
        sb.AppendLine($".sheet {{ width: {F(wMm)}mm; height: {F(hMm)}mm; margin: 0; padding: 0; overflow: hidden; page-break-after: always; break-after: page; }}");
        sb.AppendLine(".sheet:last-child { page-break-after: auto; break-after: auto; }");
        sb.AppendLine("svg { display: block; width: 100%; height: 100%; font-family: 'ISOCPEUR', Arial, sans-serif; font-style: normal; }");
        sb.AppendLine("text { font-family: 'ISOCPEUR', Arial, sans-serif; font-style: normal; }");
        sb.AppendLine("</style></head><body>");

        foreach (var (diag, pwMm, phMm) in pages)
        {
            sb.AppendLine($"<div class=\"sheet\" style=\"width:{F(pwMm)}mm;height:{F(phMm)}mm;\">");
            sb.AppendLine(RenderDiagramSvg(diag));
            sb.AppendLine("</div>");
        }

        sb.AppendLine("</body></html>");
        return sb.ToString();
    }

    public static string RenderDiagramSvg(XElement diagram)
    {
        var model = diagram.Element("mxGraphModel")!;
        double pw = ParseD(model.Attribute("pageWidth")?.Value, 1654);
        double ph = ParseD(model.Attribute("pageHeight")?.Value, 1170);
        var root = model.Element("root")!;

        var sb = new StringBuilder();
        sb.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {F(pw)} {F(ph)}\" width=\"{F(pw)}\" height=\"{F(ph)}\">");
        sb.AppendLine($"<rect x=\"0\" y=\"0\" width=\"{F(pw)}\" height=\"{F(ph)}\" fill=\"#FFFFFF\"/>");

        // Pass 1: template & diagram lines and non-text shapes first?
        // Actually preserve exact XML order EXCEPT ensure text cells with opaque white fill appear above lines cleanly!
        var cells = root.Elements("mxCell").Where(c => (string?)c.Attribute("id") is not ("0" or "1")).ToList();

        foreach (var cell in cells)
        {
            string styleStr = (string?)cell.Attribute("style") ?? "";
            var st = ParseStyle(styleStr);
            bool isEdge = (string?)cell.Attribute("edge") == "1";
            bool isVertex = (string?)cell.Attribute("vertex") == "1";
            var geo = cell.Element("mxGeometry");
            if (geo == null) continue;

            if (isEdge)
            {
                RenderEdge(sb, geo, st);
            }
            else if (isVertex)
            {
                RenderVertex(sb, cell, geo, st);
            }
        }

        sb.AppendLine("</svg>");
        return sb.ToString();
    }

    private static void RenderEdge(StringBuilder sb, XElement geo, Dictionary<string, string> st)
    {
        var pts = new List<Pt>();
        var sp = geo.Elements("mxPoint").FirstOrDefault(p => (string?)p.Attribute("as") == "sourcePoint");
        var tp = geo.Elements("mxPoint").FirstOrDefault(p => (string?)p.Attribute("as") == "targetPoint");
        if (sp == null || tp == null) return;

        pts.Add(new Pt(ParseD(sp.Attribute("x")?.Value), ParseD(sp.Attribute("y")?.Value)));
        var arr = geo.Element("Array");
        if (arr != null)
        {
            foreach (var p in arr.Elements("mxPoint"))
                pts.Add(new Pt(ParseD(p.Attribute("x")?.Value), ParseD(p.Attribute("y")?.Value)));
        }
        pts.Add(new Pt(ParseD(tp.Attribute("x")?.Value), ParseD(tp.Attribute("y")?.Value)));

        if (pts.Count < 2) return;

        double sw = ParseD(st.GetValueOrDefault("strokeWidth"), 1.0);
        string color = st.GetValueOrDefault("strokeColor", "#000000");
        bool dashed = st.GetValueOrDefault("dashed") == "1";
        string dashAttr = "";
        if (dashed)
        {
            string pat = st.GetValueOrDefault("dashPattern", "8 5").Replace(' ', ',');
            dashAttr = $" stroke-dasharray=\"{pat}\"";
        }

        // Compute shortened line endpoints for hollow/filled arrowheads so the line doesn't cut through hollow shapes
        string startArrow = st.GetValueOrDefault("startArrow", "none");
        string endArrow = st.GetValueOrDefault("endArrow", "none");
        bool startFill = st.GetValueOrDefault("startFill", "1") == "1";
        bool endFill = st.GetValueOrDefault("endFill", "1") == "1";
        double startSize = ParseD(st.GetValueOrDefault("startSize"), 11.0);
        double endSize = ParseD(st.GetValueOrDefault("endSize"), 11.0);

        var linePts = pts.ToList();
        if (startArrow == "block") linePts[0] = MoveAlong(pts[0], pts[1], startSize);
        else if (startArrow == "diamondThin") linePts[0] = MoveAlong(pts[0], pts[1], startSize);
        if (endArrow == "block") linePts[^1] = MoveAlong(pts[^1], pts[^2], endSize);
        else if (endArrow == "diamondThin") linePts[^1] = MoveAlong(pts[^1], pts[^2], endSize);

        var d = new StringBuilder();
        d.Append($"M {F(linePts[0].X)} {F(linePts[0].Y)}");
        for (int i = 1; i < linePts.Count; i++)
            d.Append($" L {F(linePts[i].X)} {F(linePts[i].Y)}");

        sb.AppendLine($"<path d=\"{d}\" fill=\"none\" stroke=\"{color}\" stroke-width=\"{F(sw)}\" stroke-linejoin=\"miter\" stroke-linecap=\"square\"{dashAttr}/>");

        if (startArrow != "none")
            RenderArrow(sb, startArrow, pts[0], pts[1], startSize, startFill, color, sw);
        if (endArrow != "none")
            RenderArrow(sb, endArrow, pts[^1], pts[^2], endSize, endFill, color, sw);
    }

    private static void RenderArrow(StringBuilder sb, string kind, Pt tip, Pt back, double size, bool filled, string color, double sw)
    {
        double dx = back.X - tip.X;
        double dy = back.Y - tip.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-6) return;
        double ux = dx / len, uy = dy / len;
        double px = -uy, py = ux;

        if (kind == "open")
        {
            double hw = size * 0.45;
            var p1 = new Pt(tip.X + ux * size + px * hw, tip.Y + uy * size + py * hw);
            var p2 = new Pt(tip.X + ux * size - px * hw, tip.Y + uy * size - py * hw);
            sb.AppendLine($"<path d=\"M {F(p1.X)} {F(p1.Y)} L {F(tip.X)} {F(tip.Y)} L {F(p2.X)} {F(p2.Y)}\" fill=\"none\" stroke=\"{color}\" stroke-width=\"{F(Math.Max(sw, 1.15))}\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/>");
        }
        else if (kind == "block")
        {
            double hw = size * 0.48;
            var p1 = new Pt(tip.X + ux * size + px * hw, tip.Y + uy * size + py * hw);
            var p2 = new Pt(tip.X + ux * size - px * hw, tip.Y + uy * size - py * hw);
            string fill = filled ? color : "#FFFFFF";
            sb.AppendLine($"<polygon points=\"{F(tip.X)},{F(tip.Y)} {F(p1.X)},{F(p1.Y)} {F(p2.X)},{F(p2.Y)}\" fill=\"{fill}\" stroke=\"{color}\" stroke-width=\"{F(Math.Max(sw, 1.15))}\" stroke-linejoin=\"round\"/>");
        }
        else if (kind == "diamondThin")
        {
            double hw = size * 0.34;
            double mid = size * 0.5;
            var p1 = new Pt(tip.X + ux * mid + px * hw, tip.Y + uy * mid + py * hw);
            var pEnd = new Pt(tip.X + ux * size, tip.Y + uy * size);
            var p2 = new Pt(tip.X + ux * mid - px * hw, tip.Y + uy * mid - py * hw);
            string fill = filled ? color : "#FFFFFF";
            sb.AppendLine($"<polygon points=\"{F(tip.X)},{F(tip.Y)} {F(p1.X)},{F(p1.Y)} {F(pEnd.X)},{F(pEnd.Y)} {F(p2.X)},{F(p2.Y)}\" fill=\"{fill}\" stroke=\"{color}\" stroke-width=\"{F(Math.Max(sw, 1.15))}\" stroke-linejoin=\"round\"/>");
        }
    }

    private static Pt MoveAlong(Pt from, Pt towards, double dist)
    {
        double dx = towards.X - from.X, dy = towards.Y - from.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-6 || len <= dist) return from;
        return new Pt(from.X + dx / len * dist, from.Y + dy / len * dist);
    }

    private static void RenderVertex(StringBuilder sb, XElement cell, XElement geo, Dictionary<string, string> st)
    {
        double x = ParseD(geo.Attribute("x")?.Value);
        double y = ParseD(geo.Attribute("y")?.Value);
        double w = ParseD(geo.Attribute("width")?.Value);
        double h = ParseD(geo.Attribute("height")?.Value);
        string val = (string?)cell.Attribute("value") ?? "";

        double sw = ParseD(st.GetValueOrDefault("strokeWidth"), 1.0);
        string stroke = st.GetValueOrDefault("strokeColor", "#000000");
        string fill = st.GetValueOrDefault("fillColor", "none");
        double rot = ParseD(st.GetValueOrDefault("rotation"), 0);
        double fontSize = ParseD(st.GetValueOrDefault("fontSize"), 15.28);
        string align = st.GetValueOrDefault("align", "center");
        string vAlign = st.GetValueOrDefault("verticalAlign", "middle");
        bool isBold = st.GetValueOrDefault("fontStyle") == "1";
        string fontWeight = isBold ? "700" : "400";
        string shape = st.GetValueOrDefault("shape", "");

        if (st.ContainsKey("ellipse"))
        {
            double cx = x + w / 2.0, cy = y + h / 2.0;
            string eFill = fill == "none" ? "#FFFFFF" : fill;
            sb.AppendLine($"<ellipse cx=\"{F(cx)}\" cy=\"{F(cy)}\" rx=\"{F(w / 2.0)}\" ry=\"{F(h / 2.0)}\" fill=\"{eFill}\" stroke=\"{stroke}\" stroke-width=\"{F(sw)}\"/>");
            if (!string.IsNullOrEmpty(val))
                RenderMultilineText(sb, val, x + 6, y + 2, w - 12, h - 4, fontSize, "center", "middle", fontWeight, "#000000", 0);
            return;
        }

        if (shape == "umlActor")
        {
            double cx = x + w / 2.0;
            double headR = Math.Min(w, h) * 0.28;
            double headCy = y + headR + 1;
            double neckY = headCy + headR;
            double armY = y + h * 0.38;
            double hipY = y + h * 0.68;
            double botY = y + h;
            double armHalf = w * 0.50;
            double legHalf = w * 0.44;
            sb.AppendLine($"<circle cx=\"{F(cx)}\" cy=\"{F(headCy)}\" r=\"{F(headR)}\" fill=\"#FFFFFF\" stroke=\"{stroke}\" stroke-width=\"{F(sw)}\"/>");
            sb.AppendLine($"<line x1=\"{F(cx)}\" y1=\"{F(neckY)}\" x2=\"{F(cx)}\" y2=\"{F(hipY)}\" stroke=\"{stroke}\" stroke-width=\"{F(sw)}\"/>");
            sb.AppendLine($"<line x1=\"{F(cx - armHalf)}\" y1=\"{F(armY)}\" x2=\"{F(cx + armHalf)}\" y2=\"{F(armY)}\" stroke=\"{stroke}\" stroke-width=\"{F(sw)}\"/>");
            sb.AppendLine($"<line x1=\"{F(cx)}\" y1=\"{F(hipY)}\" x2=\"{F(cx - legHalf)}\" y2=\"{F(botY)}\" stroke=\"{stroke}\" stroke-width=\"{F(sw)}\"/>");
            sb.AppendLine($"<line x1=\"{F(cx)}\" y1=\"{F(hipY)}\" x2=\"{F(cx + legHalf)}\" y2=\"{F(botY)}\" stroke=\"{stroke}\" stroke-width=\"{F(sw)}\"/>");
            if (!string.IsNullOrEmpty(val))
            {
                var lines = val.Split('\n');
                double lh = fontSize * 1.18;
                for (int i = 0; i < lines.Length; i++)
                {
                    double ly = botY + 16 + i * lh;
                    sb.AppendLine($"<text x=\"{F(cx)}\" y=\"{F(ly)}\" font-size=\"{F(fontSize)}\" font-weight=\"400\" text-anchor=\"middle\" fill=\"#000000\">{Esc(lines[i])}</text>");
                }
            }
            return;
        }

        bool isTextOnly = st.ContainsKey("text");
        if (!isTextOnly)
        {
            string rStroke = st.GetValueOrDefault("strokeColor", "#000000");
            string rFill = st.GetValueOrDefault("fillColor", "#FFFFFF");
            sb.AppendLine($"<rect x=\"{F(x)}\" y=\"{F(y)}\" width=\"{F(w)}\" height=\"{F(h)}\" fill=\"{rFill}\" stroke=\"{rStroke}\" stroke-width=\"{F(sw)}\"/>");
        }
        else if (fill != "none" && !string.IsNullOrEmpty(fill))
        {
            sb.AppendLine($"<rect x=\"{F(x)}\" y=\"{F(y)}\" width=\"{F(w)}\" height=\"{F(h)}\" fill=\"{fill}\" stroke=\"none\"/>");
        }

        if (!string.IsNullOrEmpty(val))
            RenderMultilineText(sb, val, x, y, w, h, fontSize, align, vAlign, fontWeight, st.GetValueOrDefault("fontColor", "#000000"), rot);
    }

    private static void RenderMultilineText(StringBuilder sb, string text, double x, double y, double w, double h,
        double fontSize, string align, string vAlign, string fontWeight, string color, double rotation)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        double lh = fontSize * 1.16;
        double totalH = lines.Length * lh;

        double anchorX = align switch
        {
            "left" => x,
            "right" => x + w,
            _ => x + w / 2.0
        };
        string svgAnchor = align switch
        {
            "left" => "start",
            "right" => "end",
            _ => "middle"
        };

        // Visual center baseline approximation for ISOCPEUR (cap height ~0.68 em)
        double capHalf = fontSize * 0.34;
        double firstY = vAlign switch
        {
            "top" => y + fontSize * 0.85,
            "bottom" => y + h - totalH + fontSize * 0.85,
            _ => y + (h - totalH) / 2.0 + lh / 2.0 + capHalf
        };

        string transform = "";
        if (Math.Abs(rotation) > 0.01)
            transform = $" transform=\"rotate({F(rotation)} {F(x + w / 2.0)} {F(y + h / 2.0)})\"";

        if (lines.Length == 1)
        {
            sb.AppendLine($"<text x=\"{F(anchorX)}\" y=\"{F(firstY)}\" font-size=\"{F(fontSize)}\" font-weight=\"{fontWeight}\" text-anchor=\"{svgAnchor}\" fill=\"{color}\"{transform}>{Esc(lines[0])}</text>");
        }
        else
        {
            sb.AppendLine($"<g{transform}>");
            for (int i = 0; i < lines.Length; i++)
            {
                double ly = firstY + i * lh;
                sb.AppendLine($"<text x=\"{F(anchorX)}\" y=\"{F(ly)}\" font-size=\"{F(fontSize)}\" font-weight=\"{fontWeight}\" text-anchor=\"{svgAnchor}\" fill=\"{color}\">{Esc(lines[i])}</text>");
            }
            sb.AppendLine("</g>");
        }
    }

    private static Dictionary<string, string> ParseStyle(string style)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in style.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int idx = raw.IndexOf('=');
            if (idx < 0) dict[raw.Trim()] = "";
            else dict[raw[..idx].Trim()] = raw[(idx + 1)..].Trim();
        }
        return dict;
    }

    private static double ParseD(string? s, double def = 0) =>
        double.TryParse(s, NumberStyles.Float, Inv, out double v) ? v : def;
}
