using System.Text;
using System.Xml.Linq;

namespace GostDiagramGenerator;

public static class Program
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        string? configPath = null;
        string? outDirArg = null;
        string? csharpDirArg = null;
        string? dviJsonArg = null;
        string? dkJsonArg = null;
        int? pzPagesArg = null;
        bool noExport = false;

        foreach (var a in args)
        {
            if (a.StartsWith("--config=", StringComparison.OrdinalIgnoreCase))
                configPath = a["--config=".Length..].Trim('"');
            else if (a.StartsWith("--output=", StringComparison.OrdinalIgnoreCase))
                outDirArg = a["--output=".Length..].Trim('"');
            else if (a.StartsWith("--csharp=", StringComparison.OrdinalIgnoreCase))
                csharpDirArg = a["--csharp=".Length..].Trim('"');
            else if (a.StartsWith("--dvi=", StringComparison.OrdinalIgnoreCase))
                dviJsonArg = a["--dvi=".Length..].Trim('"');
            else if (a.StartsWith("--dk=", StringComparison.OrdinalIgnoreCase))
                dkJsonArg = a["--dk=".Length..].Trim('"');
            else if (a.StartsWith("--pz-pages=", StringComparison.OrdinalIgnoreCase) && int.TryParse(a["--pz-pages=".Length..], out int pp))
                pzPagesArg = pp;
            else if (a.Equals("--no-export", StringComparison.OrdinalIgnoreCase))
                noExport = true;
            else if (a.Equals("--help", StringComparison.OrdinalIgnoreCase) || a.Equals("-h", StringComparison.OrdinalIgnoreCase))
            {
                PrintHelp();
                return 0;
            }
        }

        if (configPath == null && File.Exists("project.json"))
            configPath = "project.json";

        string baseDir = configPath != null
            ? Path.GetDirectoryName(Path.GetFullPath(configPath)) ?? Directory.GetCurrentDirectory()
            : Directory.GetCurrentDirectory();

        var cfg = ProjectConfig.Load(configPath);
        if (!string.IsNullOrWhiteSpace(csharpDirArg)) cfg.CsharpSourceDir = csharpDirArg;
        if (!string.IsNullOrWhiteSpace(dviJsonArg)) cfg.DviJson = dviJsonArg;
        if (!string.IsNullOrWhiteSpace(dkJsonArg)) cfg.DkJson = dkJsonArg;
        if (pzPagesArg.HasValue) cfg.PzPagesOverride = pzPagesArg.Value;

        string outDir = !string.IsNullOrWhiteSpace(outDirArg)
            ? ResolvePath(baseDir, outDirArg)
            : Path.Combine(baseDir, "output", "Чертежи");
        Directory.CreateDirectory(outDir);

        string assetsDir = FindAssetsDir(baseDir);
        string templatePath = Path.Combine(assetsDir, "templates.drawio");
        string fontPath = Path.Combine(assetsDir, "isocpeur.ttf");

        if (!File.Exists(templatePath) || !File.Exists(fontPath))
        {
            Console.Error.WriteLine($"Ошибка: не найдены шаблоны в '{assetsDir}' (нужны templates.drawio и isocpeur.ttf).");
            return 1;
        }

        var metrics = new TextMetrics(fontPath);
        var templateDoc = XDocument.Load(templatePath);

        // Determine PZ page count (override -> output/.pz_pages.txt -> 0)
        int pzPages = cfg.PzPagesOverride;
        if (pzPages <= 0)
        {
            string autoPagesFile = Path.Combine(baseDir, "output", ".pz_pages.txt");
            if (File.Exists(autoPagesFile) && int.TryParse(File.ReadAllText(autoPagesFile).Trim(), out int detected))
                pzPages = detected;
        }

        // Load DVI spec
        string dviPath = ResolvePath(baseDir, string.IsNullOrWhiteSpace(cfg.DviJson) ? "dvi.json" : cfg.DviJson);
        var dviSpec = File.Exists(dviPath) ? AutoDviBuilder.LoadSpec(dviPath) : null;
        if (dviSpec != null)
            Console.WriteLine($"[GostDiagramGenerator] ДВИ загружена из: {dviPath}");

        // Load or auto-scan DK model
        DkModel dkModel;
        if (!string.IsNullOrWhiteSpace(cfg.DkJson) && File.Exists(ResolvePath(baseDir, cfg.DkJson)))
        {
            string dkPath = ResolvePath(baseDir, cfg.DkJson);
            Console.WriteLine($"[GostDiagramGenerator] ДК загружена из JSON: {dkPath}");
            dkModel = CSharpAstScanner.LoadJson(dkPath);
        }
        else if (!string.IsNullOrWhiteSpace(cfg.CsharpSourceDir) && Directory.Exists(ResolvePath(baseDir, cfg.CsharpSourceDir)))
        {
            string csDir = ResolvePath(baseDir, cfg.CsharpSourceDir);
            Console.WriteLine($"[GostDiagramGenerator] Авто-сканирование C#-проекта: {csDir}");
            dkModel = CSharpAstScanner.ScanDirectory(csDir);
            Console.WriteLine($"[GostDiagramGenerator] Найдено листов ДК: {dkModel.Sheets.Count} (типов: {dkModel.Sheets.Sum(s => s.Types.Count)})");
        }
        else
        {
            Console.WriteLine("[GostDiagramGenerator] Папка C# и dk.json не заданы — создаю пустую заготовку листа ДК.");
            dkModel = new DkModel { Sheets = { new DkSheetSpec { Title = cfg.Topic } } };
        }

        var modes = cfg.DesignationMode.ToLowerInvariant() switch
        {
            "guir" => new[] { true },
            "bguir" => new[] { false },
            _ => new[] { true, false }
        };

        string? browser = noExport ? null : EdgeExporter.FindBrowser();
        if (!noExport && browser == null)
            Console.WriteLine("[GostDiagramGenerator] ПРЕДУПРЕЖДЕНИЕ: Edge/Chrome не найден — сохраняю только .drawio файлы.");

        int totalErrors = 0;

        foreach (bool guirEspd in modes)
        {
            string suffix = guirEspd ? "_ГУИР" : "";
            string htmlDir = Path.Combine(outDir, "_html" + suffix);
            string pngDir = Path.Combine(outDir, guirEspd ? "PNG_ГУИР" : "PNG");
            Directory.CreateDirectory(htmlDir);
            Directory.CreateDirectory(pngDir);

            var sheets = new List<SheetSpec>();
            if (dviSpec != null)
                sheets.Add(AutoDviBuilder.Build(dviSpec, cfg, metrics, guirEspd));

            var dkSheets = AutoDkLayout.BuildSheets(dkModel, cfg, metrics, guirEspd);
            sheets.AddRange(dkSheets);

            var vedMain = VedomostBuilder.Build(metrics, cfg, pzPages, dkSheets.Count, stampGuirEspd: guirEspd, rowsGuirEspd: guirEspd);
            sheets.Add(vedMain);

            Console.WriteLine($"=== Комплект {(guirEspd ? "ГУИР ЕСПД" : "БГУИР КП")} (ПЗ: {(pzPages > 0 ? pzPages + " с." : "—")}) ===");
            var built = new List<(SheetSpec Spec, XElement Diag)>();
            foreach (var s in sheets)
            {
                var rep = OverlapChecker.Validate(s, metrics);
                Console.WriteLine($"  [{s.SheetKey}] {s.TabName}: errors={rep.Errors.Count}, warnings={rep.Warnings.Count}, crossings={rep.Crossings}");
                foreach (var e in rep.Errors.Take(10)) Console.WriteLine($"    ERROR: {e}");
                totalErrors += rep.Errors.Count;
                built.Add((s, DrawioBuilder.BuildDiagramElement(templateDoc, s)));
            }

            // Save .drawio files
            SaveDrawio(Path.Combine(outDir, $"Чертежи_{cfg.Cipher}{suffix}.drawio"), built.Select(b => b.Diag));

            int dkStart = dviSpec != null ? 1 : 0;
            if (dviSpec != null)
                SaveDrawio(Path.Combine(outDir, $"ДВИ_{cfg.Cipher}{suffix}.drawio"), [built[0].Diag]);
            SaveDrawio(Path.Combine(outDir, $"ДК_{cfg.Cipher}{suffix}.drawio"), built.Skip(dkStart).Take(dkSheets.Count).Select(b => b.Diag));
            SaveDrawio(Path.Combine(outDir, $"Ведомость_{cfg.Cipher}{suffix}.drawio"), [built[^1].Diag]);

            // Optional СТП Приложение Д variant for ГУИР mode (stamp БГУИР ... Д1, rows ГУИР ... ДВИ/ДК)
            XElement? vedStpDiag = null;
            if (guirEspd)
            {
                var vedStp = VedomostBuilder.Build(metrics, cfg, pzPages, dkSheets.Count, stampGuirEspd: false, rowsGuirEspd: true);
                vedStpDiag = DrawioBuilder.BuildDiagramElement(templateDoc, vedStp);
                SaveDrawio(Path.Combine(outDir, $"Ведомость_{cfg.Cipher}_ГУИР_СТП.drawio"), [vedStpDiag]);
            }

            // Build HTML & export PDF/PNG
            if (browser != null)
            {
                if (dviSpec != null)
                {
                    string h = Path.Combine(htmlDir, "dvi.html");
                    File.WriteAllText(h, SvgRenderer.BuildSinglePageHtml(built[0].Diag, 420, 297, fontPath), Encoding.UTF8);
                    EdgeExporter.ExportPdf(browser, h, Path.Combine(outDir, $"ДВИ_{cfg.Cipher}{suffix}.pdf"));
                    EdgeExporter.ExportPng(browser, h, Path.Combine(pngDir, $"dvi_{cfg.Cipher}{suffix.ToLowerInvariant()}.png"), 1654, 1170);
                }

                var dkBuilt = built.Skip(dkStart).Take(dkSheets.Count).ToList();
                string hDk = Path.Combine(htmlDir, "dk.html");
                File.WriteAllText(hDk, SvgRenderer.BuildMultiPageHtml(dkBuilt.Select(b => (b.Diag, b.Spec.PageWidthMm, b.Spec.PageHeightMm)).ToList(), fontPath), Encoding.UTF8);
                EdgeExporter.ExportPdf(browser, hDk, Path.Combine(outDir, $"ДК_{cfg.Cipher}{suffix}.pdf"));

                for (int i = 0; i < dkBuilt.Count; i++)
                {
                    string hOne = Path.Combine(htmlDir, $"dk_{i + 1}.html");
                    File.WriteAllText(hOne, SvgRenderer.BuildSinglePageHtml(dkBuilt[i].Diag, 420, 297, fontPath), Encoding.UTF8);
                    EdgeExporter.ExportPng(browser, hOne, Path.Combine(pngDir, $"dk_{cfg.Cipher}_{i + 1}{suffix.ToLowerInvariant()}.png"), 1654, 1170);
                }

                var allA3 = built.Take(dkStart + dkSheets.Count).ToList();
                string hAll = Path.Combine(htmlDir, "all_a3.html");
                File.WriteAllText(hAll, SvgRenderer.BuildMultiPageHtml(allA3.Select(b => (b.Diag, b.Spec.PageWidthMm, b.Spec.PageHeightMm)).ToList(), fontPath), Encoding.UTF8);
                EdgeExporter.ExportPdf(browser, hAll, Path.Combine(outDir, $"Все_чертежи_А3_{cfg.Cipher}{suffix}.pdf"));

                string hVed = Path.Combine(htmlDir, "vedomost.html");
                File.WriteAllText(hVed, SvgRenderer.BuildSinglePageHtml(built[^1].Diag, 210, 297, fontPath), Encoding.UTF8);
                EdgeExporter.ExportPdf(browser, hVed, Path.Combine(outDir, $"Ведомость_{cfg.Cipher}{suffix}.pdf"));
                EdgeExporter.ExportPng(browser, hVed, Path.Combine(pngDir, $"vedomost_{cfg.Cipher}{suffix.ToLowerInvariant()}.png"), 827, 1170);

                if (vedStpDiag != null)
                {
                    string hVedStp = Path.Combine(htmlDir, "vedomost_stp.html");
                    File.WriteAllText(hVedStp, SvgRenderer.BuildSinglePageHtml(vedStpDiag, 210, 297, fontPath), Encoding.UTF8);
                    EdgeExporter.ExportPdf(browser, hVedStp, Path.Combine(outDir, $"Ведомость_{cfg.Cipher}_ГУИР_СТП.pdf"));
                    EdgeExporter.ExportPng(browser, hVedStp, Path.Combine(pngDir, $"vedomost_{cfg.Cipher}_guir_stp.png"), 827, 1170);
                }
            }

            try { Directory.Delete(htmlDir, recursive: true); } catch { }
        }

        Console.WriteLine($"[GostDiagramGenerator] Готово! Результаты в: {outDir} (всего ошибок геометрии: {totalErrors})");
        return 0;
    }

    private static string FindAssetsDir(string baseDir)
    {
        string[] candidates =
        [
            Path.Combine(baseDir, "assets"),
            Path.Combine(AppContext.BaseDirectory, "assets"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "assets"))
        ];
        return candidates.FirstOrDefault(d => File.Exists(Path.Combine(d, "templates.drawio"))) ?? candidates[0];
    }

    private static string ResolvePath(string baseDir, string path) =>
        Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(baseDir, path));

    private static void SaveDrawio(string path, IEnumerable<XElement> diagrams)
    {
        var doc = new XDocument(new XElement("mxfile", new XAttribute("host", "drawings"), diagrams.Select(d => new XElement(d))));
        doc.Save(path, SaveOptions.DisableFormatting);
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            GostDiagramGenerator — генератор ДВИ (А3), ДК (А3) и Ведомости документов (А4) по ГОСТ 2.104 / UML 2.5.1 / СТП БГУИР 01-2024.

            Использование:
              GostDiagramGenerator [--config=project.json] [--output=output/Чертежи]
                                   [--csharp=путь_к_исходникам_cs] [--dvi=dvi.json] [--dk=dk.json]
                                   [--pz-pages=N] [--no-export]
            """);
    }
}
