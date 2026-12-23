using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace StpFormatter;

internal static class Program
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace WP = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace RelsNs = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace CtNs = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly XNamespace XML = XNamespace.Xml;

    // A4 portrait per СТП БГУИР 01–2024: left 30 mm, right 15 mm, top 20 mm, bottom 20 mm, footer 10 mm
    private const int PgW = 11906;
    private const int PgH = 16838;
    private const int MarTop = 1134;
    private const int MarBottom = 1134;
    private const int MarLeft = 1701;
    private const int MarRight = 850;
    private const int MarHeader = 567;
    private const int MarFooter = 567;
    private const int TextWidth = PgW - MarLeft - MarRight; // 9355 dxa (165 mm)

    private const int FirstLineIndent = 709;     // 1.25 cm
    private const int SecondLevelIndent = 1418;  // 2.50 cm
    private const int ExactLine = 360;           // 18 pt

    private const long MaxImgW = 5760000L;       // 160 mm in EMU
    private const long MaxImgH = 4320000L;       // 120 mm in EMU

    private sealed record TocItem(string Bookmark, string DisplayText, int Level);

    private static readonly HashSet<string> UnnumberedTopHeadings = new(StringComparer.OrdinalIgnoreCase)
    {
        "РЕФЕРАТ",
        "ВВЕДЕНИЕ",
        "ЗАКЛЮЧЕНИЕ",
        "СПИСОК ИСПОЛЬЗОВАННЫХ ИСТОЧНИКОВ",
        "СПИСОК ЛИТЕРАТУРЫ",
        "ПЕРЕЧЕНЬ УСЛОВНЫХ ОБОЗНАЧЕНИЙ",
        "ПЕРЕЧЕНЬ СОКРАЩЕНИЙ И УСЛОВНЫХ ОБОЗНАЧЕНИЙ",
        "ПЕРЕЧЕНЬ ПРИНЯТЫХ СОКРАЩЕНИЙ",
        "ОБОЗНАЧЕНИЯ И СОКРАЩЕНИЯ",
        "ТЕРМИНЫ И ОПРЕДЕЛЕНИЯ"
    };

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        string? configPath = null;
        string? inputArg = null;
        string? outputArg = null;
        string? pdfArg = null;
        string? titleModeOverride = null;
        bool noWord = false;
        bool noPdf = false;

        foreach (var a in args)
        {
            if (a.StartsWith("--config=", StringComparison.OrdinalIgnoreCase))
                configPath = a["--config=".Length..].Trim('"');
            else if (a.StartsWith("--input=", StringComparison.OrdinalIgnoreCase))
                inputArg = a["--input=".Length..].Trim('"');
            else if (a.StartsWith("--output=", StringComparison.OrdinalIgnoreCase))
                outputArg = a["--output=".Length..].Trim('"');
            else if (a.StartsWith("--pdf=", StringComparison.OrdinalIgnoreCase))
                pdfArg = a["--pdf=".Length..].Trim('"');
            else if (a.StartsWith("--title-mode=", StringComparison.OrdinalIgnoreCase))
                titleModeOverride = a["--title-mode=".Length..].Trim('"');
            else if (a.Equals("--no-word", StringComparison.OrdinalIgnoreCase))
                noWord = true;
            else if (a.Equals("--no-pdf", StringComparison.OrdinalIgnoreCase))
                noPdf = true;
            else if (a.Equals("--help", StringComparison.OrdinalIgnoreCase) || a.Equals("-h", StringComparison.OrdinalIgnoreCase))
            {
                PrintHelp();
                return 0;
            }
            else if (inputArg == null && !a.StartsWith("--"))
                inputArg = a.Trim('"');
        }

        if (configPath == null && File.Exists("project.json"))
            configPath = "project.json";

        var cfg = ProjectConfig.Load(configPath);
        if (!string.IsNullOrWhiteSpace(titleModeOverride))
            cfg.TitleMode = titleModeOverride;

        string baseDir = configPath != null ? Path.GetDirectoryName(Path.GetFullPath(configPath)) ?? Directory.GetCurrentDirectory() : Directory.GetCurrentDirectory();
        string inputPath = ResolvePath(baseDir, inputArg ?? cfg.InputDocx);
        if (!File.Exists(inputPath))
        {
            Console.Error.WriteLine($"Ошибка: не найден входной файл '{inputPath}'.");
            Console.Error.WriteLine("Укажите путь параметром --input=файл.docx или в project.json (поле inputDocx).");
            return 1;
        }

        string outDir = Path.Combine(baseDir, "output");
        Directory.CreateDirectory(outDir);

        string stem = Path.GetFileNameWithoutExtension(inputPath);
        string outputDocx = !string.IsNullOrWhiteSpace(outputArg)
            ? ResolvePath(baseDir, outputArg)
            : Path.Combine(outDir, $"{stem}_СТП.docx");
        string outputPdf = !string.IsNullOrWhiteSpace(pdfArg)
            ? ResolvePath(baseDir, pdfArg)
            : Path.ChangeExtension(outputDocx, ".pdf");

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputDocx)) ?? outDir);

        Console.WriteLine($"[StpFormatter] Вход : {inputPath}");
        Console.WriteLine($"[StpFormatter] Выход: {outputDocx}");
        Console.WriteLine($"[StpFormatter] Титул: {cfg.TitleMode}");

        File.Copy(inputPath, outputDocx, overwrite: true);

        List<string> bookmarks;
        int imgCount;
        int tblCount;

        using (var zip = ZipFile.Open(outputDocx, ZipArchiveMode.Update))
        {
            EnsureSettings(zip);
            EnsureStyles(zip);
            var (emptyFooterRid, pageFooterRid) = EnsureStpFooters(zip);
            (bookmarks, imgCount, tblCount) = FormatDocument(zip, cfg, emptyFooterRid, pageFooterRid);
        }

        Console.WriteLine($"[StpFormatter] Оформлено разделов/пунктов в СОДЕРЖАНИЕ: {bookmarks.Count}, рисунков: {imgCount}, таблиц: {tblCount}");

        if (!noWord && bookmarks.Count > 0)
        {
            Console.WriteLine("[StpFormatter] Синхронизация номеров страниц и проверка через MS Word...");
            var sync = WordComSync.SyncTocAndExportPdf(outputDocx, outputPdf, bookmarks, exportPdf: !noPdf);
            if (sync.Success)
            {
                Console.WriteLine($"[StpFormatter] Итого страниц: {sync.TotalPages}, несовпадений в СОДЕРЖАНИЕ: {sync.Mismatches}");
                if (!noPdf && File.Exists(outputPdf))
                    Console.WriteLine($"[StpFormatter] PDF сохранён: {outputPdf} ({new FileInfo(outputPdf).Length} Б)");
                string pagesFile = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outputDocx)) ?? outDir, ".pz_pages.txt");
                File.WriteAllText(pagesFile, sync.TotalPages.ToString(), Encoding.UTF8);
            }
            else
            {
                Console.WriteLine($"[StpFormatter] ПРЕДУПРЕЖДЕНИЕ: {sync.Message}");
                Console.WriteLine("[StpFormatter] Файл .docx сохранён. Откройте его в Word и обновите оглавление вручную.");
            }
        }
        else if (noWord)
        {
            Console.WriteLine("[StpFormatter] Режим --no-word: шаг MS Word пропущен.");
        }

        return 0;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            StpFormatter — универсальный автооформитель пояснительной записки (.docx) по СТП БГУИР 01-2024.

            Использование:
              StpFormatter [путь_к_файлу.docx] [--config=project.json] [--output=out.docx] [--pdf=out.pdf]
                           [--title-mode=generate|keep] [--no-pdf] [--no-word]
            """);
    }

    private static string ResolvePath(string baseDir, string path) =>
        Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(baseDir, path));

    private static XDocument ReadXml(ZipArchive zip, string entryName)
    {
        var entry = zip.GetEntry(entryName) ?? throw new InvalidOperationException($"В архиве .docx отсутствует {entryName}");
        using var s = entry.Open();
        return XDocument.Load(s, LoadOptions.PreserveWhitespace);
    }

    private static XDocument? TryReadXml(ZipArchive zip, string entryName)
    {
        var entry = zip.GetEntry(entryName);
        if (entry == null) return null;
        using var s = entry.Open();
        return XDocument.Load(s, LoadOptions.PreserveWhitespace);
    }

    private static void WriteXml(ZipArchive zip, string entryName, XDocument doc)
    {
        zip.GetEntry(entryName)?.Delete();
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var s = entry.Open();
        using var w = new StreamWriter(s, new UTF8Encoding(false));
        doc.Save(w, SaveOptions.DisableFormatting);
    }

    private static void EnsureSettings(ZipArchive zip)
    {
        var doc = TryReadXml(zip, "word/settings.xml");
        if (doc?.Root == null) return;
        var root = doc.Root;

        root.Element(W + "evenAndOddHeaders")?.Remove();
        if (root.Element(W + "autoHyphenation") == null)
            root.Add(new XElement(W + "autoHyphenation"));
        if (root.Element(W + "hyphenationZone") == null)
            root.Add(new XElement(W + "hyphenationZone", new XAttribute(W + "val", "284")));
        if (root.Element(W + "consecutiveHyphenLimit") == null)
            root.Add(new XElement(W + "consecutiveHyphenLimit", new XAttribute(W + "val", "3")));
        if (root.Element(W + "doNotHyphenateCaps") == null)
            root.Add(new XElement(W + "doNotHyphenateCaps"));

        WriteXml(zip, "word/settings.xml", doc);
    }

    private static void EnsureStyles(ZipArchive zip)
    {
        var doc = TryReadXml(zip, "word/styles.xml");
        if (doc?.Root == null) return;
        var root = doc.Root;

        var docDefaults = root.Element(W + "docDefaults");
        if (docDefaults != null)
        {
            var rPrDef = docDefaults.Element(W + "rPrDefault")?.Element(W + "rPr");
            if (rPrDef != null)
            {
                rPrDef.RemoveNodes();
                rPrDef.Add(
                    new XElement(W + "rFonts",
                        new XAttribute(W + "ascii", "Times New Roman"),
                        new XAttribute(W + "eastAsia", "Times New Roman"),
                        new XAttribute(W + "hAnsi", "Times New Roman"),
                        new XAttribute(W + "cs", "Times New Roman")),
                    new XElement(W + "color", new XAttribute(W + "val", "000000")),
                    new XElement(W + "sz", new XAttribute(W + "val", "28")),
                    new XElement(W + "szCs", new XAttribute(W + "val", "28")),
                    new XElement(W + "lang",
                        new XAttribute(W + "val", "ru-RU"),
                        new XAttribute(W + "eastAsia", "ru-RU"),
                        new XAttribute(W + "bidi", "ar-SA")));
            }
            var pPrDef = docDefaults.Element(W + "pPrDefault")?.Element(W + "pPr");
            if (pPrDef != null)
            {
                pPrDef.RemoveNodes();
                pPrDef.Add(
                    new XElement(W + "spacing",
                        new XAttribute(W + "before", "0"),
                        new XAttribute(W + "after", "0"),
                        new XAttribute(W + "line", ExactLine.ToString()),
                        new XAttribute(W + "lineRule", "exact")),
                    new XElement(W + "ind",
                        new XAttribute(W + "left", "0"),
                        new XAttribute(W + "right", "0"),
                        new XAttribute(W + "firstLine", "0")),
                    new XElement(W + "jc", new XAttribute(W + "val", "both")));
            }
        }

        foreach (var st in root.Elements(W + "style"))
        {
            string id = st.Attribute(W + "styleId")?.Value ?? "";
            string name = st.Element(W + "name")?.Attribute(W + "val")?.Value ?? "";
            if (id is "Normal" or "a" or "aa" or "a3" or "a5" or "ac" || name.Equals("Normal", StringComparison.OrdinalIgnoreCase))
            {
                SetStyleRPr(st, "Times New Roman", 28, false, "000000", false);
                SetStylePPr(st, "both", 0, 0, 0, 0, ExactLine, "exact");
            }
            else if (name.Equals("heading 1", StringComparison.OrdinalIgnoreCase) || name.Equals("Заголовок 1", StringComparison.OrdinalIgnoreCase))
            {
                SetStyleRPr(st, "Times New Roman", 28, true, "000000", false);
                SetStylePPr(st, "left", 0, FirstLineIndent, 0, 360, ExactLine, "exact", keepNext: true, suppressHyphens: true);
            }
            else if (name.Equals("heading 2", StringComparison.OrdinalIgnoreCase) || name.Equals("Заголовок 2", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("heading 3", StringComparison.OrdinalIgnoreCase) || name.Equals("Заголовок 3", StringComparison.OrdinalIgnoreCase))
            {
                SetStyleRPr(st, "Times New Roman", 28, true, "000000", false);
                SetStylePPr(st, "left", 0, FirstLineIndent, 360, 360, ExactLine, "exact", keepNext: true, suppressHyphens: true);
            }
            else if (name.Equals("footer", StringComparison.OrdinalIgnoreCase) || name.Equals("header", StringComparison.OrdinalIgnoreCase))
            {
                SetStyleRPr(st, "Times New Roman", 28, false, "000000", false);
                SetStylePPr(st, "right", 0, 0, 0, 0, 240, "auto");
            }
            else if (name.Equals("Hyperlink", StringComparison.OrdinalIgnoreCase))
            {
                SetStyleRPr(st, "Times New Roman", 28, false, "000000", true);
            }
        }

        WriteXml(zip, "word/styles.xml", doc);
    }

    private static (string EmptyRid, string PageRid) EnsureStpFooters(ZipArchive zip)
    {
        const string emptyTarget = "footer_stp_empty.xml";
        const string pageTarget = "footer_stp_page.xml";

        var emptyDoc = new XDocument(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(W + "ftr",
                new XAttribute(XNamespace.Xmlns + "w", W.NamespaceName),
                new XElement(W + "p",
                    new XElement(W + "pPr",
                        new XElement(W + "spacing",
                            new XAttribute(W + "before", "0"),
                            new XAttribute(W + "after", "0"),
                            new XAttribute(W + "line", "240"),
                            new XAttribute(W + "lineRule", "auto")),
                        new XElement(W + "jc", new XAttribute(W + "val", "right"))))));

        var pageDoc = new XDocument(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(W + "ftr",
                new XAttribute(XNamespace.Xmlns + "w", W.NamespaceName),
                new XElement(W + "p",
                    new XElement(W + "pPr",
                        new XElement(W + "spacing",
                            new XAttribute(W + "before", "0"),
                            new XAttribute(W + "after", "0"),
                            new XAttribute(W + "line", "240"),
                            new XAttribute(W + "lineRule", "auto")),
                        new XElement(W + "jc", new XAttribute(W + "val", "right")),
                        MakeRunProps(28)),
                    new XElement(W + "r", MakeRunProps(28), new XElement(W + "fldChar", new XAttribute(W + "fldCharType", "begin"))),
                    new XElement(W + "r", MakeRunProps(28), new XElement(W + "instrText", new XAttribute(XML + "space", "preserve"), " PAGE ")),
                    new XElement(W + "r", MakeRunProps(28), new XElement(W + "fldChar", new XAttribute(W + "fldCharType", "separate"))),
                    new XElement(W + "r", MakeRunProps(28), new XElement(W + "t", "4")),
                    new XElement(W + "r", MakeRunProps(28), new XElement(W + "fldChar", new XAttribute(W + "fldCharType", "end"))))));

        WriteXml(zip, "word/" + emptyTarget, emptyDoc);
        WriteXml(zip, "word/" + pageTarget, pageDoc);

        // Register in [Content_Types].xml
        var ctDoc = ReadXml(zip, "[Content_Types].xml");
        const string footerContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.footer+xml";
        void EnsureOverride(string partName)
        {
            if (!ctDoc.Root!.Elements(CtNs + "Override").Any(e => (string?)e.Attribute("PartName") == partName))
                ctDoc.Root.Add(new XElement(CtNs + "Override",
                    new XAttribute("PartName", partName),
                    new XAttribute("ContentType", footerContentType)));
        }
        EnsureOverride("/word/" + emptyTarget);
        EnsureOverride("/word/" + pageTarget);
        WriteXml(zip, "[Content_Types].xml", ctDoc);

        // Register in word/_rels/document.xml.rels
        var relsDoc = ReadXml(zip, "word/_rels/document.xml.rels");
        const string footerRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/footer";

        int maxId = 0;
        foreach (var rel in relsDoc.Root!.Elements(RelsNs + "Relationship"))
        {
            var m = Regex.Match((string?)rel.Attribute("Id") ?? "", @"^rId(\d+)$");
            if (m.Success && int.TryParse(m.Groups[1].Value, out int n) && n > maxId)
                maxId = n;
        }

        string EnsureRel(string target)
        {
            var existing = relsDoc.Root.Elements(RelsNs + "Relationship")
                .FirstOrDefault(e => string.Equals((string?)e.Attribute("Target"), target, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
                return (string)existing.Attribute("Id")!;
            string id = $"rId{++maxId}";
            relsDoc.Root.Add(new XElement(RelsNs + "Relationship",
                new XAttribute("Id", id),
                new XAttribute("Type", footerRelType),
                new XAttribute("Target", target)));
            return id;
        }

        string emptyRid = EnsureRel(emptyTarget);
        string pageRid = EnsureRel(pageTarget);
        WriteXml(zip, "word/_rels/document.xml.rels", relsDoc);

        return (emptyRid, pageRid);
    }

    private static (List<string> Bookmarks, int ImgCount, int TblCount) FormatDocument(
        ZipArchive zip, ProjectConfig cfg, string emptyFooterRid, string pageFooterRid)
    {
        var doc = ReadXml(zip, "word/document.xml");
        var body = doc.Root!.Element(W + "body") ?? throw new InvalidOperationException("В документе отсутствует w:body");
        var srcElements = ExpandSoftLineBreaks(body.Elements().Where(e => e.Name != W + "sectPr").ToList());

        // Build heading style map from styles.xml
        var headingStyleLevels = ReadHeadingStyleLevels(zip);

        // Find start of main content (first non-TOC top heading)
        int mainStart = FindMainStartIndex(srcElements);
        bool keepOriginalTitle = string.Equals(cfg.TitleMode, "keep", StringComparison.OrdinalIgnoreCase) && mainStart > 0;

        // Section 1: Title page + Assignment sheet blanks (pages without numbering)
        var newElements = new List<XElement>();
        if (keepOriginalTitle)
        {
            int titleEnd = mainStart;
            // Exclude old СОДЕРЖАНИЕ/ОГЛАВЛЕНИЕ block if present before ВВЕДЕНИЕ
            for (int i = 0; i < mainStart; i++)
            {
                if (srcElements[i].Name != W + "p") continue;
                string t = GetText(srcElements[i]).Trim().ToUpperInvariant();
                if (t is "СОДЕРЖАНИЕ" or "ОГЛАВЛЕНИЕ")
                {
                    titleEnd = i;
                    break;
                }
            }
            for (int i = 0; i < titleEnd; i++)
                newElements.Add(new XElement(srcElements[i]));

            // Ensure trailing section break ending Section 1
            var lastTitleP = newElements.LastOrDefault(e => e.Name == W + "p");
            if (lastTitleP == null)
            {
                lastTitleP = MakeP("");
                newElements.Add(lastTitleP);
            }
            var lpPr = lastTitleP.Element(W + "pPr");
            if (lpPr == null) { lpPr = new XElement(W + "pPr"); lastTitleP.AddFirst(lpPr); }
            lpPr.Element(W + "sectPr")?.Remove();
            lpPr.Add(MakeSectPr(emptyFooterRid, nextPageType: false));
        }
        else
        {
            newElements.AddRange(BuildTitlePageAndBlanks(cfg, emptyFooterRid));
        }

        // Placeholder index for СОДЕРЖАНИЕ (filled after scanning body headings)
        int tocInsertPos = newElements.Count;

        // Track heading metadata for TOC & formatting
        var tocItems = new List<TocItem>();
        var rawFormatted = new List<(XElement Element, string Kind, int HeadingLevel, string? TocLabel)>();

        bool inAppendix = false;
        bool inBib = false;
        bool afterTable = false;
        int imgCount = 0;
        int tblCount = 0;
        int bmCounter = 50000;
        int tocCounter = 0;

        for (int i = mainStart; i < srcElements.Count; i++)
        {
            var el = srcElements[i];

            if (el.Name == W + "tbl")
            {
                tblCount++;
                rawFormatted.Add((FormatTable(el), "tbl", 0, null));
                afterTable = true;
                continue;
            }

            if (el.Name != W + "p")
                continue;

            // Drawing paragraph?
            if (HasDrawing(el))
            {
                imgCount++;
                rawFormatted.Add((MakeDrawingParagraph(el), "img", 0, null));
                afterTable = false;
                continue;
            }

            string rawText = GetText(el);
            string text = rawText.Trim();
            if (text.Length == 0)
            {
                if (inAppendix)
                    rawFormatted.Add((MakeCodeParagraph(""), "code", 0, null));
                continue;
            }

            // Skip stale TOC entries if encountered directly
            string upper = text.ToUpperInvariant();
            if (upper is "СОДЕРЖАНИЕ" or "ОГЛАВЛЕНИЕ")
            {
                i = SkipOldTocBlock(srcElements, i + 1) - 1;
                continue;
            }

            // Appendix heading: ПРИЛОЖЕНИЕ А [(обязательное)] [Название] (also works if typed without spaces)
            var appMatch = Regex.Match(text, @"^ПРИЛОЖЕНИЕ\s+([А-ЯЁA-Z])(?:\s*(\([^)]+\)))?\s*(.*)$", RegexOptions.IgnoreCase);
            if (appMatch.Success && !text.Contains("представлен", StringComparison.OrdinalIgnoreCase) && text.Length <= 140)
            {
                inAppendix = true;
                inBib = false;
                afterTable = false;
                string letter = appMatch.Groups[1].Value.ToUpperInvariant();
                string status = appMatch.Groups[2].Success ? appMatch.Groups[2].Value.ToLowerInvariant() : "";
                string appTitle = appMatch.Groups[3].Success ? appMatch.Groups[3].Value.Trim() : "";

                // Peek next 2 paragraphs for status & title if on separate lines
                int nextIdx = i + 1;
                if (string.IsNullOrEmpty(status) && nextIdx < srcElements.Count && srcElements[nextIdx].Name == W + "p")
                {
                    string nt = GetText(srcElements[nextIdx]).Trim();
                    if (Regex.IsMatch(nt, @"^\((обязательное|справочное|рекомендуемое)\)$", RegexOptions.IgnoreCase))
                    {
                        status = nt.ToLowerInvariant();
                        i = nextIdx;
                        nextIdx++;
                    }
                }
                if (string.IsNullOrEmpty(appTitle) && nextIdx < srcElements.Count && srcElements[nextIdx].Name == W + "p")
                {
                    string nt = GetText(srcElements[nextIdx]).Trim();
                    if (nt.Length is > 0 and <= 120 && !IsListingHeader(nt) && !nt.StartsWith("В приложении", StringComparison.OrdinalIgnoreCase) && !LooksLikeCode(srcElements[nextIdx], nt))
                    {
                        appTitle = nt.TrimEnd('.');
                        i = nextIdx;
                    }
                }

                string bm = $"_TocStp_{++tocCounter:D2}";
                string tocLabel = $"Приложение {letter}" +
                                  (status.Length > 0 ? $" {status}" : "") +
                                  (appTitle.Length > 0 ? $" {appTitle}" : "");
                tocItems.Add(new TocItem(bm, tocLabel, 1));

                var pApp1 = MakeP($"ПРИЛОЖЕНИЕ {letter}", jc: "center", bold: true, before: 0, after: (status.Length == 0 && appTitle.Length == 0) ? 360 : 0, keepNext: true, pageBreakBefore: true, suppressHyphens: true);
                WrapWithBookmark(pApp1, bmCounter++, bm);
                rawFormatted.Add((pApp1, "h1", 1, tocLabel));

                if (status.Length > 0)
                    rawFormatted.Add((MakeP(status, jc: "center", bold: true, after: appTitle.Length == 0 ? 360 : 0, keepNext: true, suppressHyphens: true), "appmeta", 0, null));
                if (appTitle.Length > 0)
                    rawFormatted.Add((MakeP(appTitle, jc: "center", bold: true, after: 360, keepNext: true, suppressHyphens: true), "appmeta", 0, null));
                continue;
            }

            // Inside Appendix A: code & listing captions
            if (inAppendix)
            {
                if (IsListingHeader(text))
                {
                    rawFormatted.Add((MakeP(NormalizeDashes(text).TrimEnd('.'), jc: "left", firstLine: FirstLineIndent, before: 360, after: 180, keepNext: true, suppressHyphens: true), "listing", 0, null));
                }
                else if (text.StartsWith("В приложении", StringComparison.OrdinalIgnoreCase) && !LooksLikeCode(el, text))
                {
                    rawFormatted.Add((MakeP(NormalizeDashes(text), jc: "both", firstLine: FirstLineIndent), "body", 0, null));
                }
                else
                {
                    rawFormatted.Add((MakeCodeParagraph(rawText), "code", 0, null));
                }
                continue;
            }

            // Unnumbered top headings (ВВЕДЕНИЕ, ЗАКЛЮЧЕНИЕ, СПИСОК ИСПОЛЬЗОВАННЫХ ИСТОЧНИКОВ, ...)
            string cleanTop = text.TrimEnd('.').ToUpperInvariant();
            if (UnnumberedTopHeadings.Contains(cleanTop))
            {
                inBib = cleanTop is "СПИСОК ИСПОЛЬЗОВАННЫХ ИСТОЧНИКОВ" or "СПИСОК ЛИТЕРАТУРЫ";
                afterTable = false;
                string bm = $"_TocStp_{++tocCounter:D2}";
                string display = ToTitleHeading(cleanTop);
                tocItems.Add(new TocItem(bm, display, 1));
                var hp = MakeP(cleanTop, jc: "center", bold: true, after: 360, keepNext: true, pageBreakBefore: true, suppressHyphens: true);
                WrapWithBookmark(hp, bmCounter++, bm);
                rawFormatted.Add((hp, "h1", 1, display));
                continue;
            }

            // Bibliography items
            if (inBib)
            {
                string bibText = NormalizeDashes(text);
                bibText = Regex.Replace(bibText, @"https?://\S+", u => AddUrlBreakHints(u.Value));
                rawFormatted.Add((MakeP(bibText, jc: "both", firstLine: FirstLineIndent), "bib", 0, null));
                continue;
            }

            // Table caption / continuation
            if (Regex.IsMatch(text, @"^Продолжение\s+таблицы\s+\d", RegexOptions.IgnoreCase))
            {
                rawFormatted.Add((MakeP(text.TrimEnd('.'), jc: "left", firstLine: 0, before: 0, after: 0, keepNext: true, pageBreakBefore: true, suppressHyphens: true), "tblcap", 0, null));
                afterTable = false;
                continue;
            }
            var tblCapMatch = Regex.Match(text, @"^Таблица\s+([А-ЯЁA-Z]?\d+(?:\.\d+)?)\s*[-–—.]?\s*(.*)$", RegexOptions.IgnoreCase);
            if (tblCapMatch.Success && text.Length <= 180)
            {
                string cap = $"Таблица {tblCapMatch.Groups[1].Value}";
                string rest = tblCapMatch.Groups[2].Value.Trim().TrimEnd('.');
                if (rest.Length > 0) cap += $"\u00A0– {rest}";
                rawFormatted.Add((MakeP(cap, jc: "left", firstLine: 0, before: 360, after: 0, keepNext: true, suppressHyphens: true), "tblcap", 0, null));
                afterTable = false;
                continue;
            }

            // Figure caption
            var figCapMatch = Regex.Match(text, @"^(?:Рисунок|Рис\.?)\s*([А-ЯЁA-Z]?\d+(?:\.\d+)?)\s*[-–—.]?\s*(.+)$", RegexOptions.IgnoreCase);
            if (figCapMatch.Success && text.Length <= 200)
            {
                string cap = $"Рисунок {figCapMatch.Groups[1].Value}\u00A0– {figCapMatch.Groups[2].Value.Trim().TrimEnd('.')}";
                rawFormatted.Add((MakeP(cap, jc: "center", after: 360, suppressHyphens: true), "figcap", 0, null));
                afterTable = false;
                continue;
            }

            // Numbered headings (Level 3 -> Level 2 -> Level 1)
            string? styleId = el.Element(W + "pPr")?.Element(W + "pStyle")?.Attribute(W + "val")?.Value;
            int styleLevel = styleId != null && headingStyleLevels.TryGetValue(styleId, out int sl) ? sl : 0;

            var h3Match = Regex.Match(text, @"^(\d+\.\d+\.\d+)\.?\s+(.+)$");
            if (h3Match.Success && IsLikelyHeading(text, h3Match.Groups[2].Value, styleLevel, expectedLevel: 3))
            {
                string num = h3Match.Groups[1].Value;
                string hTitle = h3Match.Groups[2].Value.Trim().TrimEnd('.');
                string full = $"{num} {hTitle}";
                string bm = $"_TocStp_{++tocCounter:D2}";
                tocItems.Add(new TocItem(bm, full, 3));
                var hp = MakeP(full, jc: "left", firstLine: FirstLineIndent, before: 360, after: 360, bold: true, keepNext: true, suppressHyphens: true);
                WrapWithBookmark(hp, bmCounter++, bm);
                rawFormatted.Add((hp, "h3", 3, full));
                afterTable = false;
                continue;
            }

            var h2Match = Regex.Match(text, @"^(\d+\.\d+)\.?\s+(.+)$");
            if (h2Match.Success && IsLikelyHeading(text, h2Match.Groups[2].Value, styleLevel, expectedLevel: 2))
            {
                string num = h2Match.Groups[1].Value;
                string hTitle = h2Match.Groups[2].Value.Trim().TrimEnd('.');
                string full = $"{num} {hTitle}";
                string bm = $"_TocStp_{++tocCounter:D2}";
                tocItems.Add(new TocItem(bm, full, 2));
                var hp = MakeP(full, jc: "left", firstLine: FirstLineIndent, before: 360, after: 360, bold: true, keepNext: true, suppressHyphens: true);
                WrapWithBookmark(hp, bmCounter++, bm);
                rawFormatted.Add((hp, "h2", 2, full));
                afterTable = false;
                continue;
            }

            var h1Match = Regex.Match(text, @"^(\d+)\.?\s+(.+)$");
            if (h1Match.Success && IsLikelySection1Heading(el, text, h1Match.Groups[2].Value, styleLevel))
            {
                string num = h1Match.Groups[1].Value;
                string rawTitle = h1Match.Groups[2].Value.Trim().TrimEnd('.');
                string upperTitle = $"{num} {rawTitle.ToUpperInvariant()}";
                string tocTitle = $"{num} {char.ToUpperInvariant(rawTitle[0])}{rawTitle[1..].ToLowerInvariant()}";
                // Preserve acronyms/Latin words if originally all-uppercase only in non-leading tokens
                if (rawTitle.Any(char.IsLower))
                    tocTitle = $"{num} {rawTitle}";

                string bm = $"_TocStp_{++tocCounter:D2}";
                tocItems.Add(new TocItem(bm, tocTitle, 1));
                var hp = MakeP(upperTitle, jc: "left", firstLine: FirstLineIndent, before: 0, after: 360, bold: true, keepNext: true, pageBreakBefore: true, suppressHyphens: true);
                WrapWithBookmark(hp, bmCounter++, bm);
                rawFormatted.Add((hp, "h1", 1, tocTitle));
                afterTable = false;
                continue;
            }

            // Formula line like "P = B + K · L, (3.1)"
            var formulaMatch = Regex.Match(text, @"^(.{2,60}?)\s*\((\d+\.\d+)\)\s*$");
            if (formulaMatch.Success && text.Contains('=') && !text.Contains('.'))
            {
                rawFormatted.Add((MakeFormulaParagraph(formulaMatch.Groups[1].Value.Trim(), $"({formulaMatch.Groups[2].Value})"), "formula", 0, null));
                afterTable = false;
                continue;
            }

            // Regular paragraph (preserve inline monospace code paragraphs outside appendix if explicitly monospace)
            if (LooksLikeCode(el, text) && rawText.Contains('{'))
            {
                rawFormatted.Add((MakeCodeParagraph(rawText), "code", 0, null));
                afterTable = false;
                continue;
            }

            string bodyText = NormalizeDashes(text);
            int indent = Regex.IsMatch(bodyText, @"^[а-яё]\)\s+") ? SecondLevelIndent : FirstLineIndent;
            int before = afterTable ? 360 : 0;
            afterTable = false;
            rawFormatted.Add((MakeP(bodyText, jc: "both", firstLine: indent, before: before), "body", 0, null));
        }

        // Spacing polish between adjacent headings / figure captions per СТП
        for (int k = 0; k < rawFormatted.Count - 1; k++)
        {
            var cur = rawFormatted[k];
            var next = rawFormatted[k + 1];
            // If H1 is immediately followed by H2, H1 after=0
            if (cur.Kind == "h1" && next.Kind == "h2")
                cur.Element.Element(W + "pPr")?.Element(W + "spacing")?.SetAttributeValue(W + "after", "0");
            // If H2 is immediately followed by H3, H2 after=0
            if (cur.Kind == "h2" && next.Kind == "h3")
                cur.Element.Element(W + "pPr")?.Element(W + "spacing")?.SetAttributeValue(W + "after", "0");
            // Avoid double blank space between figcap (after=360) and heading (before=360)
            if (cur.Kind == "figcap" && next.Kind is "h2" or "h3")
                cur.Element.Element(W + "pPr")?.Element(W + "spacing")?.SetAttributeValue(W + "after", "0");
        }

        // Insert СОДЕРЖАНИЕ at page 4
        var tocElements = BuildToc(tocItems);
        newElements.InsertRange(tocInsertPos, tocElements);

        // Append formatted body
        foreach (var item in rawFormatted)
            newElements.Add(item.Element);

        // Final section properties (Section 2: page numbers right-aligned in footer)
        newElements.Add(MakeSectPr(pageFooterRid, nextPageType: true));

        body.RemoveNodes();
        foreach (var e in newElements)
            body.Add(e);

        WriteXml(zip, "word/document.xml", doc);
        return (tocItems.Select(t => t.Bookmark).ToList(), imgCount, tblCount);
    }

    private static Dictionary<string, int> ReadHeadingStyleLevels(ZipArchive zip)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var doc = TryReadXml(zip, "word/styles.xml");
        if (doc?.Root == null) return map;

        foreach (var st in doc.Root.Elements(W + "style"))
        {
            string? id = st.Attribute(W + "styleId")?.Value;
            string name = st.Element(W + "name")?.Attribute(W + "val")?.Value ?? "";
            if (id == null) continue;
            if (name.Equals("heading 1", StringComparison.OrdinalIgnoreCase) || name.Equals("Заголовок 1", StringComparison.OrdinalIgnoreCase) || id == "1")
                map[id] = 1;
            else if (name.Equals("heading 2", StringComparison.OrdinalIgnoreCase) || name.Equals("Заголовок 2", StringComparison.OrdinalIgnoreCase) || id == "2")
                map[id] = 2;
            else if (name.Equals("heading 3", StringComparison.OrdinalIgnoreCase) || name.Equals("Заголовок 3", StringComparison.OrdinalIgnoreCase) || id == "3")
                map[id] = 3;
        }
        return map;
    }

    private static int FindMainStartIndex(List<XElement> elements)
    {
        for (int i = 0; i < elements.Count; i++)
        {
            if (elements[i].Name != W + "p") continue;
            string t = GetText(elements[i]).Trim().TrimEnd('.').ToUpperInvariant();
            if (t is "ВВЕДЕНИЕ" or "РЕФЕРАТ" or "ПЕРЕЧЕНЬ УСЛОВНЫХ ОБОЗНАЧЕНИЙ" or "ПЕРЕЧЕНЬ СОКРАЩЕНИЙ И УСЛОВНЫХ ОБОЗНАЧЕНИЙ")
                return i;
        }
        // Fallback: after СОДЕРЖАНИЕ/ОГЛАВЛЕНИЕ block
        for (int i = 0; i < elements.Count; i++)
        {
            if (elements[i].Name != W + "p") continue;
            string t = GetText(elements[i]).Trim().ToUpperInvariant();
            if (t is "СОДЕРЖАНИЕ" or "ОГЛАВЛЕНИЕ")
                return SkipOldTocBlock(elements, i + 1);
        }
        return 0;
    }

    private static int SkipOldTocBlock(List<XElement> elements, int start)
    {
        int i = start;
        while (i < elements.Count)
        {
            var el = elements[i];
            if (el.Name != W + "p") break;
            string t = GetText(el).Trim();
            string up = t.TrimEnd('.').ToUpperInvariant();
            if (t.Length == 0) { i++; continue; }
            if (UnnumberedTopHeadings.Contains(up) && !Regex.IsMatch(t, @"\d+$"))
                return i;
            if (el.Descendants(W + "instrText").Any(x => x.Value.Contains("PAGEREF") || x.Value.Contains("TOC")))
            {
                i++;
                continue;
            }
            if (Regex.IsMatch(t, @"\.{2,}\s*\d+$") || Regex.IsMatch(t, @"\t\d+$"))
            {
                i++;
                continue;
            }
            break;
        }
        return i;
    }

    private static bool IsLikelySection1Heading(XElement p, string fullText, string titlePart, int styleLevel)
    {
        if (titlePart.EndsWith(';') || titlePart.EndsWith(',')) return false;
        if (titlePart.Length > 100) return false;
        if (styleLevel == 1) return true;

        bool isAllCaps = titlePart.Where(char.IsLetter).All(char.IsUpper);
        if (isAllCaps && titlePart.Any(char.IsLetter)) return true;

        bool isBold = p.Descendants(W + "r").Where(r => !string.IsNullOrWhiteSpace(GetText(r)))
            .All(r => r.Element(W + "rPr")?.Element(W + "b") != null);
        return isBold && titlePart.Length <= 80 && !titlePart.Contains('.');
    }

    private static bool IsLikelyHeading(string fullText, string titlePart, int styleLevel, int expectedLevel)
    {
        if (titlePart.EndsWith(';') || titlePart.EndsWith(',')) return false;
        if (fullText.Length > 120) return false;
        if (styleLevel == expectedLevel) return true;
        return !titlePart.Contains(". ") && char.IsLetter(titlePart[0]);
    }

    private static bool IsListingHeader(string text) =>
        Regex.IsMatch(text, @"^(Листинг\s+[А-ЯЁA-Z]\.\d+|Файл\s+\S+\.\w+)", RegexOptions.IgnoreCase);

    private static bool LooksLikeCode(XElement p, string text)
    {
        var fonts = p.Descendants(W + "rFonts")
            .Select(f => ((string?)f.Attribute(W + "ascii") ?? "").ToLowerInvariant());
        if (fonts.Any(f => f.Contains("courier") || f.Contains("consolas") || f.Contains("cascadia") || f.Contains("mono")))
            return true;
        return text.StartsWith("using ") || text.StartsWith("public ") || text.StartsWith("private ") ||
               text.StartsWith("protected ") || text.StartsWith("namespace ") || text.StartsWith("def ") ||
               text.StartsWith("class ") || text.StartsWith("import ") || text.StartsWith("//");
    }

    private static string ToTitleHeading(string upper)
    {
        if (upper.Length == 0) return upper;
        return char.ToUpperInvariant(upper[0]) + upper[1..].ToLowerInvariant();
    }

    private static List<XElement> BuildTitlePageAndBlanks(ProjectConfig cfg, string emptyFooterRid)
    {
        var list = new List<XElement>();
        list.Add(MakeP("Министерство образования Республики Беларусь", jc: "center", suppressHyphens: true));
        list.Add(MakeP("", jc: "center"));
        list.Add(MakeP("Учреждение образования", jc: "center", suppressHyphens: true));
        list.Add(MakeP(cfg.University, jc: "center", suppressHyphens: true));
        list.Add(MakeP("", jc: "left"));
        list.Add(MakeP(cfg.Faculty, jc: "left", suppressHyphens: true));
        list.Add(MakeP(cfg.Department, jc: "left", suppressHyphens: true));
        for (int i = 0; i < 6; i++) list.Add(MakeP("", jc: "center"));
        list.Add(MakeP("ПОЯСНИТЕЛЬНАЯ ЗАПИСКА", jc: "center", suppressHyphens: true));
        list.Add(MakeP("к курсовому проекту по дисциплине", jc: "center", suppressHyphens: true));
        list.Add(MakeP($"«{cfg.Discipline}»", jc: "center", suppressHyphens: true));
        list.Add(MakeP("на тему", jc: "center", suppressHyphens: true));
        list.Add(MakeP(cfg.Topic.ToUpperInvariant(), jc: "center", bold: true, suppressHyphens: true));
        list.Add(MakeP("", jc: "center"));
        list.Add(MakeP(cfg.PzDesignation, jc: "center", suppressHyphens: true));
        for (int i = 0; i < 4; i++) list.Add(MakeP("", jc: "center"));

        var tbl = new XElement(W + "tbl",
            new XElement(W + "tblPr",
                new XElement(W + "tblW", new XAttribute(W + "w", TextWidth.ToString()), new XAttribute(W + "type", "dxa")),
                new XElement(W + "tblBorders",
                    new XElement(W + "top", new XAttribute(W + "val", "none")),
                    new XElement(W + "left", new XAttribute(W + "val", "none")),
                    new XElement(W + "bottom", new XAttribute(W + "val", "none")),
                    new XElement(W + "right", new XAttribute(W + "val", "none")),
                    new XElement(W + "insideH", new XAttribute(W + "val", "none")),
                    new XElement(W + "insideV", new XAttribute(W + "val", "none"))),
                new XElement(W + "tblLayout", new XAttribute(W + "type", "fixed"))),
            new XElement(W + "tblGrid",
                new XElement(W + "gridCol", new XAttribute(W + "w", "3600")),
                new XElement(W + "gridCol", new XAttribute(W + "w", "3255")),
                new XElement(W + "gridCol", new XAttribute(W + "w", "2500"))),
            MakeSigRow($"Студент гр. {cfg.StudentGroup}", cfg.StudentName, 360),
            MakeSigRow(cfg.SupervisorTitle, cfg.SupervisorName, 0));
        list.Add(tbl);

        for (int i = 0; i < 10; i++) list.Add(MakeP("", jc: "center"));
        list.Add(MakeP($"{cfg.City} {cfg.Year}", jc: "center", suppressHyphens: true));

        // Two blank pages (pp. 2-3) reserved for double-sided Assignment Sheet (Задание на КП)
        // Page 1 ends with explicit break onto page 2
        var br1 = MakeP("", jc: "center");
        br1.Add(new XElement(W + "r", new XElement(W + "br", new XAttribute(W + "type", "page"))));
        list.Add(br1);

        // Page 2 (blank) ends with explicit break onto page 3
        var p2 = MakeP(" ", jc: "center");
        p2.Add(new XElement(W + "r", new XElement(W + "br", new XAttribute(W + "type", "page"))));
        list.Add(p2);

        // Page 3 (blank) ends Section 1; nextPage section break moves СОДЕРЖАНИЕ onto page 4
        var p3 = MakeP(" ", jc: "center");
        p3.Element(W + "pPr")!.Add(MakeSectPr(emptyFooterRid, nextPageType: true));
        list.Add(p3);

        return list;
    }

    private static XElement MakeSigRow(string leftText, string rightText, int afterRow)
    {
        XElement Cell(int w, string txt, string jc) =>
            new(W + "tc",
                new XElement(W + "tcPr",
                    new XElement(W + "tcW", new XAttribute(W + "w", w.ToString()), new XAttribute(W + "type", "dxa")),
                    new XElement(W + "vAlign", new XAttribute(W + "val", "center"))),
                MakeP(txt, jc: jc, after: afterRow, suppressHyphens: true));

        return new XElement(W + "tr",
            new XElement(W + "trPr", new XElement(W + "cantSplit")),
            Cell(3600, leftText, "left"),
            Cell(3255, "", "center"),
            Cell(2500, rightText, "right"));
    }

    private static List<XElement> BuildToc(IReadOnlyList<TocItem> items)
    {
        var list = new List<XElement>
        {
            MakeP("СОДЕРЖАНИЕ", jc: "center", bold: true, after: 360, keepNext: true, suppressHyphens: true)
        };

        foreach (var item in items)
        {
            int left = (item.Level - 1) * 284;
            var p = new XElement(W + "p",
                new XElement(W + "pPr",
                    new XElement(W + "suppressAutoHyphens"),
                    new XElement(W + "tabs",
                        new XElement(W + "tab",
                            new XAttribute(W + "val", "right"),
                            new XAttribute(W + "leader", "dot"),
                            new XAttribute(W + "pos", TextWidth.ToString()))),
                    new XElement(W + "spacing",
                        new XAttribute(W + "before", "0"),
                        new XAttribute(W + "after", "0"),
                        new XAttribute(W + "line", ExactLine.ToString()),
                        new XAttribute(W + "lineRule", "exact")),
                    new XElement(W + "ind",
                        new XAttribute(W + "left", left.ToString()),
                        new XAttribute(W + "right", "0"),
                        new XAttribute(W + "firstLine", "0")),
                    new XElement(W + "jc", new XAttribute(W + "val", "left")),
                    MakeRunProps(28)),
                new XElement(W + "r", MakeRunProps(28), new XElement(W + "t", new XAttribute(XML + "space", "preserve"), item.DisplayText)),
                new XElement(W + "r", MakeRunProps(28), new XElement(W + "tab")),
                new XElement(W + "r", MakeRunProps(28), new XElement(W + "fldChar", new XAttribute(W + "fldCharType", "begin"))),
                new XElement(W + "r", MakeRunProps(28), new XElement(W + "instrText", new XAttribute(XML + "space", "preserve"), $" PAGEREF {item.Bookmark} \\h ")),
                new XElement(W + "r", MakeRunProps(28), new XElement(W + "fldChar", new XAttribute(W + "fldCharType", "separate"))),
                new XElement(W + "r", MakeRunProps(28), new XElement(W + "t", "4")),
                new XElement(W + "r", MakeRunProps(28), new XElement(W + "fldChar", new XAttribute(W + "fldCharType", "end"))));
            list.Add(p);
        }

        return list;
    }

    private static XElement FormatTable(XElement srcTbl)
    {
        var rows = srcTbl.Elements(W + "tr").ToList();
        int colCount = rows.Count > 0 ? rows[0].Elements(W + "tc").Count() : 1;
        var gridCols = srcTbl.Element(W + "tblGrid")?.Elements(W + "gridCol")
            .Select(g => int.TryParse((string?)g.Attribute(W + "w"), out int w) ? w : 1000).ToList() ?? [];

        int[] colWidths = new int[Math.Max(1, colCount)];
        if (gridCols.Count == colCount && gridCols.Sum() > 0)
        {
            double ratio = (double)TextWidth / gridCols.Sum();
            int used = 0;
            for (int c = 0; c < colCount - 1; c++)
            {
                colWidths[c] = Math.Max(400, (int)Math.Round(gridCols[c] * ratio));
                used += colWidths[c];
            }
            colWidths[^1] = Math.Max(400, TextWidth - used);
        }
        else
        {
            int even = TextWidth / colWidths.Length;
            for (int c = 0; c < colWidths.Length; c++) colWidths[c] = even;
            colWidths[^1] += TextWidth - even * colWidths.Length;
        }

        var tbl = new XElement(W + "tbl",
            new XElement(W + "tblPr",
                new XElement(W + "tblW", new XAttribute(W + "w", TextWidth.ToString()), new XAttribute(W + "type", "dxa")),
                new XElement(W + "tblBorders",
                    Border("top"), Border("left"), Border("bottom"), Border("right"), Border("insideH"), Border("insideV")),
                new XElement(W + "tblLayout", new XAttribute(W + "type", "fixed")),
                new XElement(W + "tblCellMar",
                    new XElement(W + "top", new XAttribute(W + "w", "40"), new XAttribute(W + "type", "dxa")),
                    new XElement(W + "left", new XAttribute(W + "w", "80"), new XAttribute(W + "type", "dxa")),
                    new XElement(W + "bottom", new XAttribute(W + "w", "40"), new XAttribute(W + "type", "dxa")),
                    new XElement(W + "right", new XAttribute(W + "w", "80"), new XAttribute(W + "type", "dxa")))),
            new XElement(W + "tblGrid", colWidths.Select(cw => new XElement(W + "gridCol", new XAttribute(W + "w", cw.ToString())))));

        for (int r = 0; r < rows.Count; r++)
        {
            var srcCells = rows[r].Elements(W + "tc").ToList();
            bool isHeader = r == 0;
            var trPr = new XElement(W + "trPr", new XElement(W + "cantSplit"));
            if (isHeader) trPr.Add(new XElement(W + "tblHeader"));
            var tr = new XElement(W + "tr", trPr);

            for (int c = 0; c < srcCells.Count; c++)
            {
                int cw = c < colWidths.Length ? colWidths[c] : colWidths[^1];
                string txt = NormalizeDashes(GetText(srcCells[c]).Trim());
                if (txt.Length == 0) txt = "–";
                var tc = new XElement(W + "tc",
                    new XElement(W + "tcPr",
                        new XElement(W + "tcW", new XAttribute(W + "w", cw.ToString()), new XAttribute(W + "type", "dxa")),
                        new XElement(W + "vAlign", new XAttribute(W + "val", "center"))),
                    MakeP(txt, jc: isHeader ? "center" : "left", line: 240, lineRule: "auto", bold: isHeader, suppressHyphens: true, sz: 24));
                tr.Add(tc);
            }
            tbl.Add(tr);
        }
        return tbl;
    }

    private static XElement Border(string name) =>
        new(W + name,
            new XAttribute(W + "val", "single"),
            new XAttribute(W + "sz", "4"),
            new XAttribute(W + "space", "0"),
            new XAttribute(W + "color", "000000"));

    private static XElement MakeFormulaParagraph(string expr, string num) =>
        new(W + "p",
            new XElement(W + "pPr",
                new XElement(W + "suppressAutoHyphens"),
                new XElement(W + "tabs",
                    new XElement(W + "tab", new XAttribute(W + "val", "center"), new XAttribute(W + "pos", "4677")),
                    new XElement(W + "tab", new XAttribute(W + "val", "right"), new XAttribute(W + "pos", TextWidth.ToString()))),
                new XElement(W + "spacing",
                    new XAttribute(W + "before", "360"),
                    new XAttribute(W + "after", "360"),
                    new XAttribute(W + "line", ExactLine.ToString()),
                    new XAttribute(W + "lineRule", "exact")),
                new XElement(W + "jc", new XAttribute(W + "val", "left")),
                MakeRunProps(28)),
            new XElement(W + "r", MakeRunProps(28), new XElement(W + "tab")),
            new XElement(W + "r", MakeRunProps(28, italic: true), new XElement(W + "t", expr)),
            new XElement(W + "r", MakeRunProps(28), new XElement(W + "tab")),
            new XElement(W + "r", MakeRunProps(28), new XElement(W + "t", num)));

    private static XElement MakeDrawingParagraph(XElement src)
    {
        var drawing = new XElement(src.Descendants(W + "drawing").First());
        var anchor = drawing.Element(WP + "anchor");
        if (anchor != null)
        {
            var extent = anchor.Element(WP + "extent")!;
            long cx = long.Parse(extent.Attribute("cx")!.Value);
            long cy = long.Parse(extent.Attribute("cy")!.Value);
            (cx, cy) = ClampImageSize(cx, cy);
            var graphic = anchor.Element(A + "graphic")!;
            UpdateGraphicExtent(graphic, cx, cy);
            anchor.ReplaceWith(new XElement(WP + "inline",
                new XAttribute("distT", "0"), new XAttribute("distB", "0"),
                new XAttribute("distL", "0"), new XAttribute("distR", "0"),
                new XElement(WP + "extent", new XAttribute("cx", cx.ToString()), new XAttribute("cy", cy.ToString())),
                new XElement(WP + "effectExtent", new XAttribute("l", "0"), new XAttribute("t", "0"), new XAttribute("r", "0"), new XAttribute("b", "0")),
                new XElement(anchor.Element(WP + "docPr")!),
                new XElement(anchor.Element(WP + "cNvGraphicFramePr")!),
                new XElement(graphic)));
        }
        else if (drawing.Element(WP + "inline") is { } inline)
        {
            var extent = inline.Element(WP + "extent")!;
            long cx = long.Parse(extent.Attribute("cx")!.Value);
            long cy = long.Parse(extent.Attribute("cy")!.Value);
            (cx, cy) = ClampImageSize(cx, cy);
            extent.SetAttributeValue("cx", cx.ToString());
            extent.SetAttributeValue("cy", cy.ToString());
            if (inline.Element(A + "graphic") is { } g) UpdateGraphicExtent(g, cx, cy);
        }

        return new XElement(W + "p",
            new XElement(W + "pPr",
                new XElement(W + "keepNext"),
                new XElement(W + "suppressAutoHyphens"),
                new XElement(W + "spacing",
                    new XAttribute(W + "before", "360"),
                    new XAttribute(W + "after", "360"),
                    new XAttribute(W + "line", "240"),
                    new XAttribute(W + "lineRule", "auto")),
                new XElement(W + "jc", new XAttribute(W + "val", "center"))),
            new XElement(W + "r", new XElement(W + "rPr", new XElement(W + "noProof")), drawing));
    }

    private static (long cx, long cy) ClampImageSize(long cx, long cy)
    {
        double scale = 1.0;
        if (cx > MaxImgW) scale = Math.Min(scale, (double)MaxImgW / cx);
        if (cy > MaxImgH) scale = Math.Min(scale, (double)MaxImgH / cy);
        return scale < 1.0 ? ((long)Math.Round(cx * scale), (long)Math.Round(cy * scale)) : (cx, cy);
    }

    private static void UpdateGraphicExtent(XElement graphic, long cx, long cy)
    {
        foreach (var ext in graphic.Descendants(A + "ext"))
        {
            if (ext.Attribute("cx") != null && ext.Attribute("cy") != null)
            {
                ext.SetAttributeValue("cx", cx.ToString());
                ext.SetAttributeValue("cy", cy.ToString());
            }
        }
    }

    private static XElement MakeCodeParagraph(string line)
    {
        var p = new XElement(W + "p",
            new XElement(W + "pPr",
                new XElement(W + "suppressAutoHyphens"),
                new XElement(W + "spacing",
                    new XAttribute(W + "before", "0"),
                    new XAttribute(W + "after", "0"),
                    new XAttribute(W + "line", "280"),
                    new XAttribute(W + "lineRule", "exact")),
                new XElement(W + "ind",
                    new XAttribute(W + "left", "0"),
                    new XAttribute(W + "right", "0"),
                    new XAttribute(W + "firstLine", "0")),
                new XElement(W + "jc", new XAttribute(W + "val", "left")),
                MakeRunProps(20, font: "Courier New", noProof: true)));
        if (line.Length > 0)
            p.Add(new XElement(W + "r",
                MakeRunProps(20, font: "Courier New", noProof: true),
                new XElement(W + "t", new XAttribute(XML + "space", "preserve"), line)));
        return p;
    }

    private static XElement MakeSectPr(string footerRid, bool nextPageType)
    {
        var s = new XElement(W + "sectPr",
            new XElement(W + "footerReference", new XAttribute(W + "type", "default"), new XAttribute(R + "id", footerRid)),
            new XElement(W + "footerReference", new XAttribute(W + "type", "first"), new XAttribute(R + "id", footerRid)));
        if (nextPageType)
            s.Add(new XElement(W + "type", new XAttribute(W + "val", "nextPage")));
        s.Add(
            new XElement(W + "pgSz", new XAttribute(W + "w", PgW.ToString()), new XAttribute(W + "h", PgH.ToString())),
            new XElement(W + "pgMar",
                new XAttribute(W + "top", MarTop.ToString()),
                new XAttribute(W + "right", MarRight.ToString()),
                new XAttribute(W + "bottom", MarBottom.ToString()),
                new XAttribute(W + "left", MarLeft.ToString()),
                new XAttribute(W + "header", MarHeader.ToString()),
                new XAttribute(W + "footer", MarFooter.ToString()),
                new XAttribute(W + "gutter", "0")),
            new XElement(W + "cols", new XAttribute(W + "space", "708")));
        return s;
    }

    private static XElement MakeP(string text, string jc = "both", int left = 0, int firstLine = 0,
        int before = 0, int after = 0, int line = ExactLine, string lineRule = "exact",
        bool bold = false, bool italic = false, bool keepNext = false, bool pageBreakBefore = false,
        bool suppressHyphens = false, int sz = 28, string font = "Times New Roman")
    {
        var pPr = new XElement(W + "pPr");
        if (pageBreakBefore) pPr.Add(new XElement(W + "pageBreakBefore"));
        if (keepNext) pPr.Add(new XElement(W + "keepNext"));
        if (suppressHyphens) pPr.Add(new XElement(W + "suppressAutoHyphens"));
        pPr.Add(new XElement(W + "spacing",
            new XAttribute(W + "before", before.ToString()),
            new XAttribute(W + "after", after.ToString()),
            new XAttribute(W + "line", line.ToString()),
            new XAttribute(W + "lineRule", lineRule)));
        pPr.Add(new XElement(W + "ind",
            new XAttribute(W + "left", left.ToString()),
            new XAttribute(W + "right", "0"),
            new XAttribute(W + "firstLine", firstLine.ToString())));
        pPr.Add(new XElement(W + "jc", new XAttribute(W + "val", jc)));
        pPr.Add(MakeRunProps(sz, bold, italic, font));

        var p = new XElement(W + "p", pPr);
        if (text.Length > 0)
            p.Add(new XElement(W + "r",
                MakeRunProps(sz, bold, italic, font),
                new XElement(W + "t", new XAttribute(XML + "space", "preserve"), text)));
        return p;
    }

    private static XElement MakeRunProps(int sz = 28, bool bold = false, bool italic = false, string font = "Times New Roman", bool noProof = false)
    {
        var rPr = new XElement(W + "rPr",
            new XElement(W + "rFonts",
                new XAttribute(W + "ascii", font),
                new XAttribute(W + "eastAsia", font),
                new XAttribute(W + "hAnsi", font),
                new XAttribute(W + "cs", font)));
        if (bold) rPr.Add(new XElement(W + "b"), new XElement(W + "bCs"));
        if (italic) rPr.Add(new XElement(W + "i"), new XElement(W + "iCs"));
        if (noProof) rPr.Add(new XElement(W + "noProof"));
        rPr.Add(new XElement(W + "color", new XAttribute(W + "val", "000000")));
        rPr.Add(new XElement(W + "sz", new XAttribute(W + "val", sz.ToString())));
        rPr.Add(new XElement(W + "szCs", new XAttribute(W + "val", sz.ToString())));
        rPr.Add(new XElement(W + "u", new XAttribute(W + "val", "none")));
        return rPr;
    }

    private static void SetStyleRPr(XElement st, string font, int sz, bool bold, string color, bool noUnderline)
    {
        var rPr = st.Element(W + "rPr");
        if (rPr == null) { rPr = new XElement(W + "rPr"); st.Add(rPr); }
        rPr.RemoveNodes();
        rPr.Add(new XElement(W + "rFonts",
            new XAttribute(W + "ascii", font), new XAttribute(W + "eastAsia", font),
            new XAttribute(W + "hAnsi", font), new XAttribute(W + "cs", font)));
        if (bold) rPr.Add(new XElement(W + "b"));
        rPr.Add(new XElement(W + "color", new XAttribute(W + "val", color)));
        rPr.Add(new XElement(W + "sz", new XAttribute(W + "val", sz.ToString())));
        rPr.Add(new XElement(W + "szCs", new XAttribute(W + "val", sz.ToString())));
        if (noUnderline) rPr.Add(new XElement(W + "u", new XAttribute(W + "val", "none")));
    }

    private static void SetStylePPr(XElement st, string jc, int left, int firstLine, int before, int after, int line, string lineRule, bool keepNext = false, bool suppressHyphens = false)
    {
        var pPr = st.Element(W + "pPr");
        if (pPr == null)
        {
            pPr = new XElement(W + "pPr");
            var anchor = st.Element(W + "link") ?? st.Element(W + "next") ?? st.Element(W + "basedOn") ?? st.Element(W + "name");
            if (anchor != null) anchor.AddAfterSelf(pPr);
            else st.AddFirst(pPr);
        }
        pPr.RemoveNodes();
        if (keepNext) pPr.Add(new XElement(W + "keepNext"));
        if (suppressHyphens) pPr.Add(new XElement(W + "suppressAutoHyphens"));
        pPr.Add(new XElement(W + "spacing",
            new XAttribute(W + "before", before.ToString()),
            new XAttribute(W + "after", after.ToString()),
            new XAttribute(W + "line", line.ToString()),
            new XAttribute(W + "lineRule", lineRule)));
        pPr.Add(new XElement(W + "ind",
            new XAttribute(W + "left", left.ToString()),
            new XAttribute(W + "right", "0"),
            new XAttribute(W + "firstLine", firstLine.ToString())));
        pPr.Add(new XElement(W + "jc", new XAttribute(W + "val", jc)));
    }

    private static void WrapWithBookmark(XElement p, int bmId, string bmName)
    {
        var pPr = p.Element(W + "pPr");
        var rest = p.Elements().Where(e => e != pPr).ToList();
        p.RemoveNodes();
        if (pPr != null) p.Add(pPr);
        p.Add(new XElement(W + "bookmarkStart", new XAttribute(W + "id", bmId.ToString()), new XAttribute(W + "name", bmName)));
        foreach (var r in rest) p.Add(r);
        p.Add(new XElement(W + "bookmarkEnd", new XAttribute(W + "id", bmId.ToString())));
    }

    private static string GetText(XElement el) => string.Concat(el.Descendants(W + "t").Select(t => t.Value));

    private static bool HasDrawing(XElement el) =>
        el.Descendants(WP + "inline").Any() || el.Descendants(WP + "anchor").Any();

    private static List<XElement> ExpandSoftLineBreaks(List<XElement> elements)
    {
        var result = new List<XElement>(elements.Count);
        foreach (var el in elements)
        {
            if (el.Name != W + "p" || HasDrawing(el) || el.Descendants(W + "fldChar").Any())
            {
                result.Add(el);
                continue;
            }

            bool hasSoftBr = el.Descendants(W + "br").Any(br =>
            {
                string? t = (string?)br.Attribute(W + "type");
                return string.IsNullOrEmpty(t) || t.Equals("textWrapping", StringComparison.OrdinalIgnoreCase);
            });

            if (!hasSoftBr)
            {
                result.Add(el);
                continue;
            }

            var pPr = el.Element(W + "pPr");
            var current = new XElement(W + "p");
            if (pPr != null) current.Add(new XElement(pPr));

            foreach (var child in el.Elements())
            {
                if (child.Name == W + "pPr") continue;
                if (child.Name != W + "r")
                {
                    current.Add(new XElement(child));
                    continue;
                }

                var rPr = child.Element(W + "rPr");
                XElement? runBuf = null;
                void FlushRun()
                {
                    if (runBuf != null)
                    {
                        current.Add(runBuf);
                        runBuf = null;
                    }
                }

                foreach (var rChild in child.Elements())
                {
                    if (rChild.Name == W + "rPr") continue;
                    if (rChild.Name == W + "br")
                    {
                        string? brType = (string?)rChild.Attribute(W + "type");
                        if (string.IsNullOrEmpty(brType) || brType.Equals("textWrapping", StringComparison.OrdinalIgnoreCase))
                        {
                            FlushRun();
                            result.Add(current);
                            current = new XElement(W + "p");
                            if (pPr != null) current.Add(new XElement(pPr));
                            continue;
                        }
                    }

                    if (runBuf == null)
                    {
                        runBuf = new XElement(W + "r");
                        if (rPr != null) runBuf.Add(new XElement(rPr));
                    }
                    runBuf.Add(new XElement(rChild));
                }
                FlushRun();
            }

            result.Add(current);
        }
        return result;
    }

    private static string AddUrlBreakHints(string url)
    {
        // Keep trailing punctuation (.,;) intact so break hint is never inserted right before the final dot
        int coreEnd = url.Length;
        while (coreEnd > 0 && url[coreEnd - 1] is '.' or ',' or ';' or ')')
            coreEnd--;
        string core = url[..coreEnd];
        string tail = url[coreEnd..];
        core = core.Replace("/", "/\u200B").Replace(".", ".\u200B");
        return core + tail;
    }

    private static string NormalizeDashes(string s)
    {
        s = s.Replace(" — ", "\u00A0– ");
        s = s.Replace("— ", "– ");
        s = s.Replace(" —", "\u00A0–");
        s = s.Replace("—", "–");
        s = s.Replace(" – ", "\u00A0– ");
        return s;
    }
}
