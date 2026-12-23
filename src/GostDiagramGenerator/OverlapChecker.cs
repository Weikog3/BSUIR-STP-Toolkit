namespace GostDiagramGenerator;

public sealed class OverlapReport
{
    public List<string> Errors { get; } = new();
    public List<string> Warnings { get; } = new();
    public int Crossings { get; set; }
    public bool Ok => Errors.Count == 0;
}

public static class OverlapChecker
{
    public static OverlapReport Validate(SheetSpec sheet, TextMetrics metrics)
    {
        var report = new OverlapReport();
        if (sheet.IsVedomost) return report;

        // Collect all solid obstacle boxes
        var obstacles = new List<(string Id, RectBox Box, string Kind)>();

        foreach (var b in sheet.Boxes)
            obstacles.Add((b.Id, b.Bounds, "Box"));

        foreach (var u in sheet.UseCases)
            obstacles.Add((u.Id, u.Bounds, "UseCase"));

        foreach (var a in sheet.Actors)
        {
            obstacles.Add((a.Id, a.FigureBounds, "Actor"));
            // Also check actor label below figure
            double maxLw = metrics.MeasureMaxLineWidth(a.LabelLines, a.FontSize);
            double lh = a.FontSize * 1.2;
            var labelRect = new RectBox(
                a.CenterX - maxLw / 2.0 - 2,
                a.Y + a.H + 3,
                maxLw + 4,
                a.LabelLines.Length * lh + 2);
            obstacles.Add((a.Id + "_label", labelRect, "ActorLabel"));
        }

        // Check safe frame & forbidden zones for obstacles
        foreach (var (id, box, kind) in obstacles)
        {
            if (box.Left < sheet.SafeFrame.Left || box.Right > sheet.SafeFrame.Right ||
                box.Top < sheet.SafeFrame.Top || box.Bottom > sheet.SafeFrame.Bottom)
            {
                report.Errors.Add($"[{sheet.SheetKey}] {kind} '{id}' ({box.Left:0.#},{box.Top:0.#},{box.Right:0.#},{box.Bottom:0.#}) выходит за безопасную рамку ({sheet.SafeFrame.Left:0.#},{sheet.SafeFrame.Top:0.#},{sheet.SafeFrame.Right:0.#},{sheet.SafeFrame.Bottom:0.#})");
            }
            foreach (var fz in sheet.ForbiddenZones)
            {
                if (box.Intersects(fz))
                    report.Errors.Add($"[{sheet.SheetKey}] {kind} '{id}' ({box.Left:0.#},{box.Top:0.#},{box.Right:0.#},{box.Bottom:0.#}) заходит на запретную зону ({fz.Left:0.#},{fz.Top:0.#},{fz.Right:0.#},{fz.Bottom:0.#})");
            }
        }

        // Check pairwise obstacle overlap
        for (int i = 0; i < obstacles.Count; i++)
        {
            for (int j = i + 1; j < obstacles.Count; j++)
            {
                var a = obstacles[i];
                var b = obstacles[j];
                if (a.Box.Inflate(3).Intersects(b.Box))
                    report.Errors.Add($"[{sheet.SheetKey}] Наложение {a.Kind} '{a.Id}' и {b.Kind} '{b.Id}'");
            }
        }

        // Collect all labels (edge labels + free labels)
        var allLabels = new List<(string Id, RectBox Box, string EdgeId)>();
        foreach (var fl in sheet.FreeLabels)
            allLabels.Add((fl.Id, fl.Bounds, ""));
        foreach (var e in sheet.Edges)
        {
            for (int li = 0; li < e.Labels.Count; li++)
            {
                var lb = e.Labels[li];
                allLabels.Add(($"{e.Id}_lbl{li}({lb.Text})", lb.Bounds, e.Id));
            }
        }

        // Check labels against forbidden zones, obstacles, and other labels
        foreach (var (lid, lbox, _) in allLabels)
        {
            if (lbox.Left < sheet.SafeFrame.Left || lbox.Right > sheet.SafeFrame.Right ||
                lbox.Top < sheet.SafeFrame.Top || lbox.Bottom > sheet.SafeFrame.Bottom)
            {
                report.Errors.Add($"[{sheet.SheetKey}] Подпись '{lid}' выходит за рамку");
            }
            foreach (var fz in sheet.ForbiddenZones)
            {
                if (lbox.Intersects(fz))
                    report.Errors.Add($"[{sheet.SheetKey}] Подпись '{lid}' заходит на запретную зону");
            }
            foreach (var (oid, obox, okind) in obstacles)
            {
                if (lbox.Intersects(obox))
                    report.Errors.Add($"[{sheet.SheetKey}] Подпись '{lid}' пересекает {okind} '{oid}'");
            }
        }

        for (int i = 0; i < allLabels.Count; i++)
        {
            for (int j = i + 1; j < allLabels.Count; j++)
            {
                if (allLabels[i].Box.Intersects(allLabels[j].Box))
                    report.Errors.Add($"[{sheet.SheetKey}] Наложение подписей '{allLabels[i].Id}' и '{allLabels[j].Id}'");
            }
        }

        // Check edge segments against obstacles & forbidden zones & crossings
        var allSegs = new List<(string EdgeId, Pt A, Pt B, bool IsBus)>();
        foreach (var e in sheet.Edges)
        {
            for (int k = 0; k < e.Points.Count - 1; k++)
            {
                var a = e.Points[k];
                var b = e.Points[k + 1];
                allSegs.Add((e.Id, a, b, e.IsBus));

                // Forbidden zones
                foreach (var fz in sheet.ForbiddenZones)
                {
                    if (SegmentIntersectsRect(a, b, fz))
                        report.Errors.Add($"[{sheet.SheetKey}] Линия '{e.Id}' ({a.X:0.#},{a.Y:0.#})->({b.X:0.#},{b.Y:0.#}) заходит на запретную зону ({fz.Left:0.#},{fz.Top:0.#},{fz.Right:0.#},{fz.Bottom:0.#})");
                }

                // Obstacles (shrink slightly so touching border at endpoint is fine)
                foreach (var (oid, obox, okind) in obstacles)
                {
                    if (okind == "ActorLabel")
                    {
                        if (SegmentIntersectsRect(a, b, obox))
                            report.Errors.Add($"[{sheet.SheetKey}] Линия '{e.Id}' пересекает подпись актера '{oid}'");
                        continue;
                    }

                    bool isEndpointBox = (k == 0 && oid == e.IgnoreStartNodeId) ||
                                         (k == e.Points.Count - 2 && oid == e.IgnoreEndNodeId);
                    var testRect = isEndpointBox ? obox.Inflate(-3) : obox.Inflate(-1);
                    if (testRect.W > 0 && testRect.H > 0 && SegmentIntersectsRect(a, b, testRect))
                        report.Errors.Add($"[{sheet.SheetKey}] Линия '{e.Id}' ({a.X:0.#},{a.Y:0.#})->({b.X:0.#},{b.Y:0.#}) проходит сквозь {okind} '{oid}'");
                }

                // Check line through non-parent labels (except if OpaqueBg)
                foreach (var (lid, lbox, parentEdgeId) in allLabels)
                {
                    if (parentEdgeId == e.Id) continue;
                    if (SegmentIntersectsRect(a, b, lbox.Inflate(-1)))
                        report.Warnings.Add($"[{sheet.SheetKey}] Линия '{e.Id}' пересекает подпись '{lid}'");
                }
            }
        }

        // Count proper interior crossings between different edges
        for (int i = 0; i < allSegs.Count; i++)
        {
            for (int j = i + 1; j < allSegs.Count; j++)
            {
                var s1 = allSegs[i];
                var s2 = allSegs[j];
                if (s1.EdgeId == s2.EdgeId) continue;
                if (s1.IsBus || s2.IsBus) continue;
                if (ProperSegmentsCross(s1.A, s1.B, s2.A, s2.B))
                {
                    report.Crossings++;
                    // Check orthogonal crossings on class diagrams
                    bool s1Ortho = Math.Abs(s1.A.X - s1.B.X) < 0.5 || Math.Abs(s1.A.Y - s1.B.Y) < 0.5;
                    bool s2Ortho = Math.Abs(s2.A.X - s2.B.X) < 0.5 || Math.Abs(s2.A.Y - s2.B.Y) < 0.5;
                    if (!s1Ortho || !s2Ortho)
                        report.Warnings.Add($"[{sheet.SheetKey}] Неквадратное пересечение линий '{s1.EdgeId}' и '{s2.EdgeId}'");
                }
            }
        }

        // Check text overflow inside UseCase ellipses (inscribed width ≈ 0.84*W for slightly rounded text)
        foreach (var u in sheet.UseCases)
        {
            var lines = u.Text.Split('\n');
            double maxLw = metrics.MeasureMaxLineWidth(lines, u.FontSize);
            if (maxLw > u.W * 0.90)
                report.Errors.Add($"[{sheet.SheetKey}] Текст в эллипсе '{u.Id}' ({maxLw:0.#}px) слишком широк для ширины {u.W:0.#}px: {u.Text.Replace("\n", " / ")}");
        }

        // Check FreeLabel width vs actual text width
        foreach (var fl in sheet.FreeLabels)
        {
            double tw = metrics.MeasureWidth(fl.Text, fl.FontSize);
            if (tw > fl.W + 2)
                report.Errors.Add($"[{sheet.SheetKey}] Текст FreeLabel '{fl.Id}' ({tw:0.#}px) шире заданной ширины {fl.W:0.#}px: {fl.Text}");
        }

        return report;
    }

    private static bool SegmentIntersectsRect(Pt a, Pt b, RectBox r)
    {
        if (r.Contains(a) || r.Contains(b)) return true;
        Pt tl = new(r.Left, r.Top), tr = new(r.Right, r.Top);
        Pt br = new(r.Right, r.Bottom), bl = new(r.Left, r.Bottom);
        return SegmentsIntersect(a, b, tl, tr) ||
               SegmentsIntersect(a, b, tr, br) ||
               SegmentsIntersect(a, b, br, bl) ||
               SegmentsIntersect(a, b, bl, tl);
    }

    private static double Cross(Pt o, Pt a, Pt b) =>
        (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

    private static bool OnSegment(Pt p, Pt q, Pt r) =>
        q.X <= Math.Max(p.X, r.X) + 1e-6 && q.X >= Math.Min(p.X, r.X) - 1e-6 &&
        q.Y <= Math.Max(p.Y, r.Y) + 1e-6 && q.Y >= Math.Min(p.Y, r.Y) - 1e-6;

    private static bool SegmentsIntersect(Pt p1, Pt q1, Pt p2, Pt q2)
    {
        double d1 = Cross(p1, q1, p2);
        double d2 = Cross(p1, q1, q2);
        double d3 = Cross(p2, q2, p1);
        double d4 = Cross(p2, q2, q1);
        if (((d1 > 1e-6 && d2 < -1e-6) || (d1 < -1e-6 && d2 > 1e-6)) &&
            ((d3 > 1e-6 && d4 < -1e-6) || (d3 < -1e-6 && d4 > 1e-6)))
            return true;
        if (Math.Abs(d1) <= 1e-6 && OnSegment(p1, p2, q1)) return true;
        if (Math.Abs(d2) <= 1e-6 && OnSegment(p1, q2, q1)) return true;
        if (Math.Abs(d3) <= 1e-6 && OnSegment(p2, p1, q2)) return true;
        if (Math.Abs(d4) <= 1e-6 && OnSegment(p2, q1, q2)) return true;
        return false;
    }

    private static bool ProperSegmentsCross(Pt p1, Pt q1, Pt p2, Pt q2)
    {
        double d1 = Cross(p1, q1, p2);
        double d2 = Cross(p1, q1, q2);
        double d3 = Cross(p2, q2, p1);
        double d4 = Cross(p2, q2, q1);
        return ((d1 > 1e-3 && d2 < -1e-3) || (d1 < -1e-3 && d2 > 1e-3)) &&
               ((d3 > 1e-3 && d4 < -1e-3) || (d3 < -1e-3 && d4 > 1e-3));
    }
}
