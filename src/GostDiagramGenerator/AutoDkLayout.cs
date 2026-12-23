namespace GostDiagramGenerator;

public static class AutoDkLayout
{
    public static List<SheetSpec> BuildSheets(DkModel model, ProjectConfig cfg, TextMetrics m, bool guirEspd)
    {
        var sheets = new List<SheetSpec>();
        int total = Math.Max(1, model.Sheets.Count);

        for (int sIdx = 0; sIdx < total; sIdx++)
        {
            var src = sIdx < model.Sheets.Count ? model.Sheets[sIdx] : new DkSheetSpec { Title = "Классы проекта" };
            int sheetNumber = sIdx + 1;
            bool isForm1 = sIdx == 0;

            var sheet = new SheetSpec
            {
                SheetKey = isForm1 ? "p1" : $"p_dk{sheetNumber}",
                TemplateDiagramId = isForm1 ? "p1" : "p2",
                TabName = isForm1 ? "ДК - лист 1 (форма 1)" : $"ДК - лист {sheetNumber} (форма 2а)",
                PageWidth = 1654,
                PageHeight = 1170,
                PageWidthMm = 420,
                PageHeightMm = 297,
                IsForm1 = isForm1,
                SafeFrame = new RectBox(86, 27, 1541, 1116),
                ForbiddenZones =
                {
                    new RectBox(78.76, 19.69, 362 - 78.76, 83 - 19.69),
                    isForm1
                        ? new RectBox(898, 925, 1635 - 898, 1150 - 925)
                        : new RectBox(898, 1083, 1635 - 898, 1150 - 1083)
                }
            };

            if (isForm1)
                StampHelper.ApplyForm1Dk(sheet, cfg, m, total, guirEspd);
            else
                StampHelper.ApplyForm2aDk(sheet, cfg, m, sheetNumber, guirEspd);

            if (!string.IsNullOrWhiteSpace(src.Title))
            {
                string title = src.Title.Length > 88 ? src.Title[..87] + "…" : src.Title;
                double tw = m.MeasureWidth(title, 14.5) + 12;
                sheet.FreeLabels.Add(new FreeLabel
                {
                    Id = $"lbl_pkg_{sheetNumber}",
                    Text = title,
                    X = 385, Y = 38, W = Math.Min(1100, tw), H = 24,
                    FontSize = 14.5, Bold = true
                });
            }

            // Lay out boxes in a clean multi-column grid avoiding Box 26 (top-left) and title block (bottom-right)
            double fs = src.Types.Count > 6 ? 11.4 : 12.2;
            var boxesByName = new Dictionary<string, UmlBox>(StringComparer.Ordinal);
            var boxes = src.Types.Select((t, i) => new UmlBox
            {
                Id = $"dk{sheetNumber}_t{i}_{Sanitize(t.Name)}",
                Stereotype = t.Stereotype,
                Name = t.Name,
                IsEnum = t.IsEnum,
                IsAbstract = t.IsAbstract,
                Attributes = t.Attributes.ToList(),
                Methods = t.Methods.ToList()
            }).ToList();

            foreach (var b in boxes)
                m.LayoutUmlBox(b, 0, 0, minWidth: 165, fontSize: fs, padX: 8);

            // Compute grid column count (3 or 4 columns max)
            int cols = boxes.Count switch
            {
                <= 2 => Math.Max(1, boxes.Count),
                <= 6 => 3,
                _ => 4
            };
            double leftMargin = 104;
            double rightLimit = 1612;
            double topMargin = 102;
            double gapX = 44;
            double gapY = 44;

            // Clamp box widths if total exceeds sheet width and gracefully truncate any overlong line so text never overflows borders
            double maxPerCol = (rightLimit - leftMargin - gapX * (cols - 1)) / cols;
            foreach (var b in boxes)
            {
                if (b.W > maxPerCol)
                {
                    b.W = Math.Max(130, maxPerCol);
                    double innerMax = b.W - 22;
                    for (int i = 0; i < b.Attributes.Count; i++)
                        b.Attributes[i] = FitText(m, b.Attributes[i], b.FontSize, innerMax);
                    for (int i = 0; i < b.Methods.Count; i++)
                        b.Methods[i] = FitText(m, b.Methods[i], b.FontSize, innerMax);
                }
            }

            // Position boxes row by row
            var rows = new List<List<UmlBox>>();
            for (int i = 0; i < boxes.Count; i += cols)
                rows.Add(boxes.Skip(i).Take(cols).ToList());

            double curY = topMargin;
            for (int r = 0; r < rows.Count; r++)
            {
                var row = rows[r];
                double curX = leftMargin;
                double rowMaxH = 0;
                foreach (var b in row)
                {
                    b.X = curX;
                    b.Y = curY;

                    // If box overlaps title block forbidden zone, shrink font or nudge left cleanly
                    var titleZone = sheet.ForbiddenZones[1];
                    if (b.Bounds.Intersects(titleZone))
                    {
                        double availH = titleZone.Top - 16 - b.Y;
                        if (availH >= 60)
                        {
                            // Keep compact by capping displayed line height slightly
                            double scale = availH / b.H;
                            b.LineHeight = Math.Max(11.5, b.LineHeight * scale);
                            b.HeaderH = Math.Max(26, b.HeaderH * scale);
                            b.AttrH = b.ShowAttrSection ? b.Attributes.Count * b.LineHeight + 6 : 0;
                            b.MethH = b.ShowMethSection ? b.Methods.Count * b.LineHeight + 6 : 0;
                            b.H = b.HeaderH + b.AttrH + b.MethH;
                        }
                    }

                    // Keep within SafeFrame bottom
                    if (b.Bottom > sheet.SafeFrame.Bottom - 10)
                    {
                        b.Y = Math.Max(topMargin, sheet.SafeFrame.Bottom - 10 - b.H);
                    }

                    boxesByName[b.Name] = b;
                    sheet.Boxes.Add(b);
                    curX += b.W + gapX;
                    rowMaxH = Math.Max(rowMaxH, b.H);
                }
                curY += rowMaxH + gapY;
            }

            // Draw concise orthogonal edges ONLY between boxes in the same sheet (direct adjacent) or list them cleanly in a compact note
            var deferredRelations = new List<DkRelationSpec>();
            int eIdx = 0;
            foreach (var rel in src.Relations)
            {
                if (!boxesByName.TryGetValue(rel.From, out var from) || !boxesByName.TryGetValue(rel.To, out var to))
                    continue;

                bool dashed = rel.Type is "realize" or "use";
                var arrow = rel.Type switch
                {
                    "inherit" or "realize" => ArrowKind.HollowTriangle,
                    "use" => ArrowKind.Open,
                    _ => ArrowKind.None
                };

                // Try clean horizontal link between same-row neighbors with nothing between them
                if (Math.Abs(from.Y - to.Y) < 40 && Math.Abs(from.CenterX - to.CenterX) > 10)
                {
                    bool fromLeft = from.CenterX < to.CenterX;
                    double sx = fromLeft ? from.Right : from.Left;
                    double tx = fromLeft ? to.Left : to.Right;
                    double y = Math.Clamp((from.CenterY + to.CenterY) / 2.0,
                        Math.Max(from.Top + 12, to.Top + 12),
                        Math.Min(from.Bottom - 12, to.Bottom - 12));
                    bool blocked = sheet.Boxes.Any(ob => ob != from && ob != to &&
                        ob.Left < Math.Max(sx, tx) && ob.Right > Math.Min(sx, tx) &&
                        ob.Top <= y && ob.Bottom >= y);

                    if (!blocked)
                    {
                        sheet.Edges.Add(new DiagramEdge
                        {
                            Id = $"e_dk{sheetNumber}_{eIdx++}",
                            Points = [new(sx, y), new(tx, y)],
                            Dashed = dashed,
                            EndArrow = arrow,
                            ArrowSize = 10,
                            IgnoreStartNodeId = from.Id,
                            IgnoreEndNodeId = to.Id
                        });
                        continue;
                    }
                }

                // Try clean vertical link between same-column neighbors with nothing between them
                if (Math.Abs(from.X - to.X) < 40 && Math.Abs(from.CenterY - to.CenterY) > 10)
                {
                    bool fromTop = from.CenterY < to.CenterY;
                    double sy = fromTop ? from.Bottom : from.Top;
                    double ty = fromTop ? to.Top : to.Bottom;
                    double x = Math.Clamp((from.CenterX + to.CenterX) / 2.0,
                        Math.Max(from.Left + 14, to.Left + 14),
                        Math.Min(from.Right - 14, to.Right - 14));
                    bool blocked = sheet.Boxes.Any(ob => ob != from && ob != to &&
                        ob.Top < Math.Max(sy, ty) && ob.Bottom > Math.Min(sy, ty) &&
                        ob.Left <= x && ob.Right >= x);

                    if (!blocked)
                    {
                        sheet.Edges.Add(new DiagramEdge
                        {
                            Id = $"e_dk{sheetNumber}_{eIdx++}",
                            Points = [new(x, sy), new(x, ty)],
                            Dashed = dashed,
                            EndArrow = arrow,
                            ArrowSize = 10,
                            IgnoreStartNodeId = from.Id,
                            IgnoreEndNodeId = to.Id
                        });
                        continue;
                    }
                }

                deferredRelations.Add(rel);
            }

            // Place non-adjacent relations in a neat UML note box in free bottom-left area (zero crossings!)
            if (deferredRelations.Count > 0)
            {
                var lines = deferredRelations.Take(12).Select(r =>
                {
                    string sym = r.Type switch
                    {
                        "inherit" => "──▷",
                        "realize" => "- -▷",
                        "association" => "──",
                        _ => "- ->"
                    };
                    string lbl = string.IsNullOrEmpty(r.Label) ? "" : $" ({r.Label})";
                    return $"{r.From} {sym} {r.To}{lbl}";
                }).ToList();

                var note = new UmlBox
                {
                    Id = $"dk{sheetNumber}_rels_note",
                    Stereotype = "<<связи листа>>",
                    Name = "Прочие отношения между классами",
                    Attributes = lines
                };
                m.LayoutUmlBox(note, leftMargin, 0, minWidth: 320, fontSize: 11.2, padX: 8);
                double noteY = sheet.SafeFrame.Bottom - 16 - note.H;
                note.Y = Math.Max(topMargin, noteY);

                bool overlapsExisting = sheet.Boxes.Any(b => b.Bounds.Inflate(4).Intersects(note.Bounds)) ||
                                        sheet.ForbiddenZones.Any(fz => fz.Intersects(note.Bounds));
                if (!overlapsExisting)
                    sheet.Boxes.Add(note);
            }

            sheets.Add(sheet);
        }

        return sheets;
    }

    private static string FitText(TextMetrics m, string text, double fontSize, double maxWidth)
    {
        if (m.MeasureWidth(text, fontSize) <= maxWidth) return text;
        string s = text;
        while (s.Length > 4 && m.MeasureWidth(s + "…", fontSize) > maxWidth)
            s = s[..^1];
        return s.Length > 1 ? s + "…" : s;
    }

    private static string Sanitize(string raw) =>
        new(raw.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
}
