using System.Text.Json;

namespace GostDiagramGenerator;

public sealed class DviSpec
{
    public string SystemName { get; set; } = "Программное средство";
    public List<DviActorSpec> LeftActors { get; set; } = new();
    public List<DviActorSpec> RightActors { get; set; } = new();
    public List<DviUseCaseSpec> MainUseCases { get; set; } = new();
    public List<DviUseCaseSpec> HelperUseCases { get; set; } = new();
    public List<DviRelationSpec> Relations { get; set; } = new();
    public List<DviRightActorLinkSpec> RightActorLinks { get; set; } = new();
}

public sealed class DviActorSpec
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? InheritsFrom { get; set; }
}

public sealed class DviUseCaseSpec
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public List<string> Actors { get; set; } = new();
}

public sealed class DviRelationSpec
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Type { get; set; } = "include"; // include | extend
}

public sealed class DviRightActorLinkSpec
{
    public string Actor { get; set; } = "";
    public string UseCase { get; set; } = "";
}

public static class AutoDviBuilder
{
    public static DviSpec LoadSpec(string path)
    {
        string json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<DviSpec>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        }) ?? new DviSpec();
    }

    public static SheetSpec Build(DviSpec spec, ProjectConfig cfg, TextMetrics m, bool guirEspd)
    {
        var sheet = new SheetSpec
        {
            SheetKey = "p0",
            TemplateDiagramId = "p0",
            TabName = "ДВИ - первый лист (форма 1)",
            PageWidth = 1654,
            PageHeight = 1170,
            PageWidthMm = 420,
            PageHeightMm = 297,
            IsForm1 = true,
            SafeFrame = new RectBox(86, 27, 1541, 1116),
            ForbiddenZones =
            {
                new RectBox(78.76, 19.69, 362 - 78.76, 83 - 19.69),
                new RectBox(898, 925, 1635 - 898, 1150 - 925)
            }
        };

        StampHelper.ApplyForm1Dvi(sheet, cfg, m, guirEspd);

        // System boundary: safely below Box 26 (y=83) and above Form 1 title block (y=925)
        double bX = 288, bY = 92, bW = 1074, bH = 815;
        sheet.Boundary = new SystemBoundary
        {
            Title = string.IsNullOrWhiteSpace(spec.SystemName) ? cfg.Topic : spec.SystemName,
            X = bX, Y = bY, W = bW, H = bH
        };

        double ucFont = 14.5;
        var allUcs = new Dictionary<string, UseCaseEllipse>(StringComparer.OrdinalIgnoreCase);

        // Left column use cases
        int leftCount = Math.Max(1, spec.MainUseCases.Count);
        double maxLeftW = spec.MainUseCases.Select(u => m.MeasureWidth(u.Text, ucFont) / 0.80).DefaultIfEmpty(300).Max();
        double lw = Math.Clamp(Math.Ceiling(maxLeftW), 260, 390);
        double lx = bX + 38;
        double topPad = bY + 48;
        double botPad = bY + bH - 24;
        double usableH = botPad - topPad;
        double lh = Math.Clamp(usableH / leftCount * 0.72, 34, 48);
        double lStep = leftCount == 1 ? 0 : (usableH - lh) / (leftCount - 1);

        for (int i = 0; i < spec.MainUseCases.Count; i++)
        {
            var src = spec.MainUseCases[i];
            double y = leftCount == 1 ? topPad + (usableH - lh) / 2.0 : topPad + i * lStep;
            var uc = new UseCaseEllipse
            {
                Id = $"uc_l_{SanitizeId(src.Id)}_{i}",
                Text = src.Text,
                X = lx, Y = y, W = lw, H = lh,
                FontSize = ucFont
            };
            allUcs[src.Id] = uc;
            sheet.UseCases.Add(uc);
        }

        // Right column use cases
        int rightCount = Math.Max(1, spec.HelperUseCases.Count);
        double maxRightW = spec.HelperUseCases.Select(u => m.MeasureWidth(u.Text, ucFont) / 0.80).DefaultIfEmpty(300).Max();
        double rw = Math.Clamp(Math.Ceiling(maxRightW), 260, 410);
        double rx = bX + bW - 38 - rw;
        double rh = Math.Clamp(usableH / rightCount * 0.72, 34, 48);
        double rStep = rightCount == 1 ? 0 : (usableH - rh) / (rightCount - 1);

        for (int i = 0; i < spec.HelperUseCases.Count; i++)
        {
            var src = spec.HelperUseCases[i];
            double y = rightCount == 1 ? topPad + (usableH - rh) / 2.0 : topPad + i * rStep;
            var uc = new UseCaseEllipse
            {
                Id = $"uc_r_{SanitizeId(src.Id)}_{i}",
                Text = src.Text,
                X = rx, Y = y, W = rw, H = rh,
                FontSize = ucFont
            };
            allUcs[src.Id] = uc;
            sheet.UseCases.Add(uc);
        }

        // Left actors: position near the vertical centroid of their connected use cases so lines never cross labels
        var leftActors = new Dictionary<string, ActorNode>(StringComparer.OrdinalIgnoreCase);
        int laCount = spec.LeftActors.Count;
        var lastPlacedBottom = 0.0;
        for (int i = 0; i < laCount; i++)
        {
            var a = spec.LeftActors[i];
            var ownedCenters = spec.MainUseCases
                .Where(u => u.Actors.Any(aid => aid.Equals(a.Id, StringComparison.OrdinalIgnoreCase)))
                .Where(u => allUcs.ContainsKey(u.Id))
                .Select(u => allUcs[u.Id].CenterY)
                .ToList();

            double targetY = ownedCenters.Count > 0
                ? ownedCenters.Average() - 36
                : (laCount == 1 ? 390 : 180 + i * 320);

            // If this actor serves lower use cases, bias slightly lower so downward rays stay clear of its label
            if (ownedCenters.Count > 0 && ownedCenters.Max() > targetY + 120)
                targetY = Math.Min(790, targetY + 45);

            double ay = Math.Clamp(targetY, Math.Max(120, lastPlacedBottom + 56), 810);
            lastPlacedBottom = ay + 72 + 28 * a.Name.Split('\n').Length;

            var node = new ActorNode
            {
                Id = $"act_l_{SanitizeId(a.Id)}",
                LabelLines = a.Name.Split('\n'),
                X = 152, Y = ay, W = 36, H = 72
            };
            leftActors[a.Id] = node;
            sheet.Actors.Add(node);
        }

        // Right actors
        var rightActors = new Dictionary<string, ActorNode>(StringComparer.OrdinalIgnoreCase);
        int raCount = spec.RightActors.Count;
        for (int i = 0; i < raCount; i++)
        {
            var a = spec.RightActors[i];
            double ay = raCount == 1 ? 420 : 250 + i * Math.Min(260, 440.0 / Math.Max(1, raCount - 1));
            var node = new ActorNode
            {
                Id = $"act_r_{SanitizeId(a.Id)}",
                LabelLines = a.Name.Split('\n'),
                X = 1482, Y = ay, W = 36, H = 72
            };
            rightActors[a.Id] = node;
            sheet.Actors.Add(node);
        }

        // Generalization between left actors
        foreach (var a in spec.LeftActors)
        {
            if (string.IsNullOrWhiteSpace(a.InheritsFrom)) continue;
            if (!leftActors.TryGetValue(a.Id, out var child) || !leftActors.TryGetValue(a.InheritsFrom, out var parent))
                continue;
            double sy = child.Y > parent.Y ? child.Y - 4 : child.Y + child.H + 26;
            double ty = child.Y > parent.Y ? parent.Y + parent.H + 26 : parent.Y - 4;
            sheet.Edges.Add(new DiagramEdge
            {
                Id = $"e_gen_{SanitizeId(a.Id)}_{SanitizeId(a.InheritsFrom)}",
                Points = [new(child.CenterX, sy), new(parent.CenterX, ty)],
                EndArrow = ArrowKind.HollowTriangle,
                ArrowSize = 13,
                StrokeWidth = 1.35,
                IgnoreStartNodeId = child.Id,
                IgnoreEndNodeId = parent.Id
            });
        }

        // Associations: left actors -> main use cases
        int assocIdx = 0;
        foreach (var uSpec in spec.MainUseCases)
        {
            if (!allUcs.TryGetValue(uSpec.Id, out var uc)) continue;
            foreach (var actorId in uSpec.Actors)
            {
                if (!leftActors.TryGetValue(actorId, out var act)) continue;
                sheet.Edges.Add(new DiagramEdge
                {
                    Id = $"e_assoc_l_{assocIdx++}",
                    Points = [new(act.X + act.W + 6, act.Y + 32), new(uc.Left, uc.CenterY)],
                    StrokeWidth = 1.2,
                    IgnoreStartNodeId = act.Id,
                    IgnoreEndNodeId = uc.Id,
                    AllowBoundaryCross = true
                });
            }
        }

        // Associations: right actors -> use cases
        foreach (var lk in spec.RightActorLinks)
        {
            if (!rightActors.TryGetValue(lk.Actor, out var act) || !allUcs.TryGetValue(lk.UseCase, out var uc))
                continue;
            sheet.Edges.Add(new DiagramEdge
            {
                Id = $"e_assoc_r_{assocIdx++}",
                Points = [new(uc.Right, uc.CenterY), new(act.X - 6, act.Y + 34)],
                StrokeWidth = 1.2,
                IgnoreStartNodeId = uc.Id,
                IgnoreEndNodeId = act.Id,
                AllowBoundaryCross = true
            });
        }

        // Include / Extend dashed arrows with staggered horizontal label placement inside the middle corridor
        double midLeft = lx + lw;
        double midRight = rx;
        var placedLabels = new List<RectBox>();
        int relIdx = 0;
        foreach (var rel in spec.Relations)
        {
            if (!allUcs.TryGetValue(rel.From, out var from) || !allUcs.TryGetValue(rel.To, out var to))
                continue;
            bool leftToRight = from.Left < to.Left;
            double sx = leftToRight ? from.Right : from.Left;
            double tx = leftToRight ? to.Left : to.Right;
            double sy = from.CenterY;
            double ty = to.CenterY;
            string stereo = rel.Type.Equals("extend", StringComparison.OrdinalIgnoreCase) ? "<<extend>>" : "<<include>>";
            double estW = m.MeasureWidth(stereo, 12.5) + 10;
            double estH = 17;

            // Search along segment parameter t in [0.5, 0.35, 0.65, 0.25, 0.75] for a non-overlapping label slot
            RectBox best = new((sx + tx) / 2.0 - estW / 2.0, (sy + ty) / 2.0 - estH / 2.0, estW, estH);
            foreach (double t in new[] { 0.50, 0.38, 0.62, 0.28, 0.72 })
            {
                double cx = Math.Clamp(sx + (tx - sx) * t, midLeft + estW / 2.0 + 4, midRight - estW / 2.0 - 4);
                double cy = sy + (ty - sy) * t;
                var cand = new RectBox(cx - estW / 2.0, cy - estH / 2.0, estW, estH);
                if (!placedLabels.Any(r => r.Intersects(cand)))
                {
                    best = cand;
                    break;
                }
            }
            placedLabels.Add(best);

            sheet.Edges.Add(new DiagramEdge
            {
                Id = $"e_rel_{relIdx++}",
                Points = [new(sx, sy), new(tx, ty)],
                Dashed = true,
                EndArrow = ArrowKind.Open,
                ArrowSize = 10,
                StrokeWidth = 1.2,
                IgnoreStartNodeId = from.Id,
                IgnoreEndNodeId = to.Id,
                Labels =
                {
                    new EdgeLabel
                    {
                        Text = stereo,
                        X = best.X, Y = best.Y, W = best.W, H = best.H,
                        FontSize = 12.5, OpaqueBg = true
                    }
                }
            });
        }

        return sheet;
    }

    private static string SanitizeId(string raw) =>
        new(raw.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
}
