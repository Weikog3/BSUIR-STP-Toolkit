using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace StpFormatter;

public static class WordComSync
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    public sealed record SyncResult(bool Success, int TotalPages, int Mismatches, string Message);

    public static SyncResult SyncTocAndExportPdf(string docxPath, string pdfPath, IReadOnlyList<string> bookmarks, bool exportPdf)
    {
        string fullDocx = Path.GetFullPath(docxPath);
        string fullPdf = Path.GetFullPath(pdfPath);
        string tempDir = Path.Combine(Path.GetTempPath(), "bsuir_stp_word_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            string bmListJson = JsonSerializer.Serialize(bookmarks);
            string bmFile = Path.Combine(tempDir, "bookmarks.json");
            string resultFile = Path.Combine(tempDir, "pages.json");
            string workDocx = Path.Combine(tempDir, "work_read.docx");
            File.Copy(fullDocx, workDocx, overwrite: true);
            File.WriteAllText(bmFile, bmListJson, new UTF8Encoding(false));

            // 1. Read exact bookmark pages & total pages on a writable temp copy in wdPrintView (never Reading Mode!)
            string psRead = Path.Combine(tempDir, "read_pages.ps1");
            File.WriteAllText(psRead, $$"""
                $ErrorActionPreference = 'Stop'
                [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
                $docx = '{{EscapePs(workDocx)}}'
                $bmFile = '{{EscapePs(bmFile)}}'
                $outFile = '{{EscapePs(resultFile)}}'
                $bms = Get-Content -Raw -Encoding UTF8 $bmFile | ConvertFrom-Json
                $word = $null
                $doc = $null
                try {
                    $word = New-Object -ComObject Word.Application
                    $word.Visible = $false
                    $word.DisplayAlerts = 0
                    try { $word.Options.AllowReadingMode = $false } catch {}
                    try { $word.Options.Pagination = $true } catch {}
                    $doc = $word.Documents.Open($docx, $false, $false)
                    try { $doc.ActiveWindow.View.Type = 3 } catch {} # wdPrintView
                    $doc.Repaginate()
                    $total = [int]$doc.ComputeStatistics(2)
                    $map = @{}
                    foreach ($bm in $bms) {
                        if ($doc.Bookmarks.Exists($bm)) {
                            $map[$bm] = [int]$doc.Bookmarks.Item($bm).Range.Information(3)
                        }
                    }
                    # Fallback if Word stayed unpaginated (all bookmarks reporting page 1 while document has > 4 pages)
                    $distinct = @($map.Values | Select-Object -Unique)
                    if ($bms.Count -gt 1 -and $total -gt 4 -and $distinct.Count -eq 1 -and $distinct[0] -eq 1) {
                        try {
                            $word.Selection.EndKey(6) | Out-Null # wdStory
                            $doc.ActiveWindow.ScrollIntoView($word.Selection.Range) | Out-Null
                        } catch {}
                        $doc.Repaginate()
                        $total = [int]$doc.ComputeStatistics(2)
                        foreach ($bm in $bms) {
                            if ($doc.Bookmarks.Exists($bm)) {
                                $pg = [int]$doc.Bookmarks.Item($bm).Range.Information(3)
                                if ($pg -le 1) {
                                    $pg = [int]$doc.Bookmarks.Item($bm).Range.Information(1)
                                }
                                $map[$bm] = $pg
                            }
                        }
                    }
                    @{ totalPages = $total; pages = $map } | ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 $outFile
                } finally {
                    if ($doc -ne $null) { $doc.Close($false) }
                    if ($word -ne $null) {
                        $word.Quit()
                        [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($word)
                    }
                }
                """, new UTF8Encoding(true));

            var (code1, _, err1) = RunPowerShell(psRead);
            if (code1 != 0 || !File.Exists(resultFile))
                return new SyncResult(false, 0, -1, $"MS Word COM недоступен или вернул ошибку: {err1.Trim()}");

            using var parsed = JsonDocument.Parse(File.ReadAllText(resultFile, Encoding.UTF8));
            int totalPages = parsed.RootElement.GetProperty("totalPages").GetInt32();
            var pageMap = new Dictionary<string, string>();
            foreach (var prop in parsed.RootElement.GetProperty("pages").EnumerateObject())
                pageMap[prop.Name] = prop.Value.GetInt32().ToString();

            var orderedPages = bookmarks.Where(pageMap.ContainsKey).Select(b => pageMap[b]).ToList();
            if (orderedPages.Count > 0)
                Console.WriteLine($"[StpFormatter] Страницы разделов: {string.Join(", ", orderedPages)}");

            // 2. Directly update cached <w:t> inside PAGEREF result runs (NEVER call Fields.Update!)
            PatchPageRefResults(fullDocx, pageMap);

            // 3. Verify and export PDF using a fresh writable temp copy in wdPrintView
            string verifyDocx = Path.Combine(tempDir, "work_verify.docx");
            File.Copy(fullDocx, verifyDocx, overwrite: true);
            string verifyFile = Path.Combine(tempDir, "verify.json");
            string psExport = Path.Combine(tempDir, "export_pdf.ps1");
            string doExport = exportPdf ? "$true" : "$false";
            File.WriteAllText(psExport, $$"""
                $ErrorActionPreference = 'Stop'
                [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
                $docx = '{{EscapePs(verifyDocx)}}'
                $pdf = '{{EscapePs(fullPdf)}}'
                $verifyFile = '{{EscapePs(verifyFile)}}'
                $doExport = {{doExport}}
                $word = $null
                $doc = $null
                try {
                    $word = New-Object -ComObject Word.Application
                    $word.Visible = $false
                    $word.DisplayAlerts = 0
                    try { $word.Options.AllowReadingMode = $false } catch {}
                    try { $word.Options.Pagination = $true } catch {}
                    $doc = $word.Documents.Open($docx, $false, $false)
                    try { $doc.ActiveWindow.View.Type = 3 } catch {} # wdPrintView
                    $doc.Repaginate()
                    $total = [int]$doc.ComputeStatistics(2)
                    $mismatches = 0
                    foreach ($fld in $doc.Fields) {
                        $code = $fld.Code.Text
                        if ($code -match 'PAGEREF\s+(_TocStp_\d{2,3})') {
                            $bm = $Matches[1]
                            if ($doc.Bookmarks.Exists($bm)) {
                                $actual = [string]$doc.Bookmarks.Item($bm).Range.Information(3)
                                $cached = $fld.Result.Text.Trim()
                                if ($actual -ne $cached) { $mismatches++ }
                            }
                        }
                    }
                    if ($doExport) {
                        $pdfDir = Split-Path -Parent $pdf
                        if (-not (Test-Path $pdfDir)) { New-Item -ItemType Directory -Path $pdfDir -Force | Out-Null }
                        $doc.ExportAsFixedFormat($pdf, 17)
                    }
                    @{ totalPages = $total; mismatches = $mismatches } | ConvertTo-Json | Set-Content -Encoding UTF8 $verifyFile
                } finally {
                    if ($doc -ne $null) { $doc.Close($false) }
                    if ($word -ne $null) {
                        $word.Quit()
                        [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($word)
                    }
                }
                """, new UTF8Encoding(true));

            var (code2, _, err2) = RunPowerShell(psExport);
            if (code2 != 0 || !File.Exists(verifyFile))
                return new SyncResult(false, totalPages, -1, $"Ошибка при проверке/экспорте PDF через Word COM: {err2.Trim()}");

            using var vDoc = JsonDocument.Parse(File.ReadAllText(verifyFile, Encoding.UTF8));
            int finalTotal = vDoc.RootElement.GetProperty("totalPages").GetInt32();
            int mismatches = vDoc.RootElement.GetProperty("mismatches").GetInt32();
            return new SyncResult(true, finalTotal, mismatches, "OK");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static void PatchPageRefResults(string docxPath, Dictionary<string, string> pageMap)
    {
        using var zip = ZipFile.Open(docxPath, ZipArchiveMode.Update);
        var entry = zip.GetEntry("word/document.xml") ?? throw new InvalidOperationException("Missing word/document.xml");
        XDocument doc;
        using (var s = entry.Open())
            doc = XDocument.Load(s, LoadOptions.PreserveWhitespace);

        foreach (var p in doc.Descendants(W + "p"))
        {
            var instrs = p.Descendants(W + "instrText").Select(x => x.Value);
            string joined = string.Concat(instrs);
            if (!joined.Contains("PAGEREF _TocStp_", StringComparison.Ordinal))
                continue;

            var match = Regex.Match(joined, @"PAGEREF\s+(_TocStp_\d{2,3})");
            if (!match.Success || !pageMap.TryGetValue(match.Groups[1].Value, out string? pageStr))
                continue;

            bool inResult = false;
            bool wrote = false;
            foreach (var r in p.Elements(W + "r"))
            {
                var fc = r.Element(W + "fldChar");
                if (fc != null)
                {
                    string? fType = (string?)fc.Attribute(W + "fldCharType");
                    if (fType == "separate") { inResult = true; continue; }
                    if (fType == "end") { inResult = false; continue; }
                }
                if (inResult)
                {
                    var t = r.Element(W + "t");
                    if (t != null)
                    {
                        t.Value = wrote ? "" : pageStr;
                        wrote = true;
                    }
                }
            }
        }

        entry.Delete();
        var newEntry = zip.CreateEntry("word/document.xml", CompressionLevel.Optimal);
        using var outStream = newEntry.Open();
        using var writer = new StreamWriter(outStream, new UTF8Encoding(false));
        doc.Save(writer, SaveOptions.DisableFormatting);
    }

    private static (int ExitCode, string StdOut, string StdErr) RunPowerShell(string scriptPath)
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{scriptPath}\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Cannot start powershell.exe");
        string stdOut = p.StandardOutput.ReadToEnd();
        string stdErr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, stdOut, stdErr);
    }

    private static string EscapePs(string s) => s.Replace("'", "''");
}
