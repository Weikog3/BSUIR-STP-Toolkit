using System.Diagnostics;

namespace GostDiagramGenerator;

public static class EdgeExporter
{
    public static string? FindBrowser()
    {
        string[] candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Google\Chrome\Application\chrome.exe"),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    public static bool ExportPdf(string browserExe, string htmlPath, string destPdf)
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "gost_export_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        string tmpPdf = Path.Combine(tmpDir, Path.GetFileName(destPdf));
        try
        {
            string uri = new Uri(Path.GetFullPath(htmlPath)).AbsoluteUri;
            RunBrowser(browserExe, $"--headless --disable-gpu --no-pdf-header-footer --print-to-pdf=\"{tmpPdf}\" \"{uri}\"");
            if (!File.Exists(tmpPdf)) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destPdf))!);
            File.Move(tmpPdf, destPdf, overwrite: true);
            return true;
        }
        finally
        {
            try { Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }

    public static bool ExportPng(string browserExe, string htmlPath, string destPng, int widthPx, int heightPx)
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "gost_export_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        string tmpPng = Path.Combine(tmpDir, Path.GetFileName(destPng));
        try
        {
            string uri = new Uri(Path.GetFullPath(htmlPath)).AbsoluteUri;
            RunBrowser(browserExe, $"--headless --disable-gpu --hide-scrollbars --window-size={widthPx},{heightPx} --screenshot=\"{tmpPng}\" \"{uri}\"");
            if (!File.Exists(tmpPng)) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destPng))!);
            File.Move(tmpPng, destPng, overwrite: true);
            return true;
        }
        finally
        {
            try { Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }

    private static void RunBrowser(string browserExe, string arguments)
    {
        var psi = new ProcessStartInfo(browserExe)
        {
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Не удалось запустить браузер для рендеринга PDF/PNG.");
        p.WaitForExit(60_000);
    }
}
