namespace GostDiagramGenerator;

public static class VedomostBuilder
{
    public static SheetSpec Build(
        TextMetrics m,
        ProjectConfig cfg,
        int pzPages,
        int dkSheets,
        bool stampGuirEspd,
        bool rowsGuirEspd)
    {
        var sheet = new SheetSpec
        {
            SheetKey = "p3",
            TemplateDiagramId = "p3",
            TabName = "Ведомость документов (А4)",
            PageWidth = 827,
            PageHeight = 1170,
            PageWidthMm = 210,
            PageHeightMm = 297,
            IsVedomost = true
        };

        string d1Code = cfg.FormatDocCode("Д1", stampGuirEspd);
        double d1W = m.MeasureWidth(d1Code, 30.55) + 4;
        double topicW = m.MeasureWidth(cfg.Topic, 15.28) + 4;

        sheet.TextOverrides["c51"] = (cfg.StudentLastName, null, null);
        sheet.TextOverrides["c53"] = (cfg.SupervisorLastName, null, null);
        sheet.TextOverrides["c60"] = (d1Code, 334.74 + (472.57 - d1W) / 2.0, d1W);
        sheet.TextOverrides["c61"] = (cfg.Topic, 334.74 + (275.66 - topicW) / 2.0, topicW);
        sheet.TextOverrides["c74"] = (cfg.GroupLabel, null, null);

        // Text document row (always БГУИР КП ... ПЗ per СТП п. 1.2.6)
        sheet.TextOverrides["c112"] = (cfg.FormatDocCode("ПЗ", guirEspd: false), null, null);
        string pzTxt = pzPages > 0 ? $"{pzPages} с." : "— с.";
        double pzW = m.MeasureWidth(pzTxt, 21.39) + 4;
        sheet.TextOverrides["c114"] = (pzTxt, 669.48 + (137.83 - pzW) / 2.0, pzW);

        // Graphical document rows
        sheet.TextOverrides["c117"] = (cfg.FormatDocCode("ДВИ", rowsGuirEspd), null, null);
        sheet.TextOverrides["c122"] = (cfg.FormatDocCode("ДК", rowsGuirEspd), null, null);

        string word = dkSheets % 10 == 1 && dkSheets % 100 != 11 ? "лист"
                    : (dkSheets % 10 is >= 2 and <= 4 && dkSheets % 100 is < 10 or > 20 ? "листа" : "листов");
        string dkTxt = $"{Math.Max(1, dkSheets)} {word}";
        double dkW = m.MeasureWidth(dkTxt, 21.39) + 4;
        sheet.TextOverrides["c125"] = (dkTxt, 669.48 + (137.83 - dkW) / 2.0, dkW);

        return sheet;
    }
}
