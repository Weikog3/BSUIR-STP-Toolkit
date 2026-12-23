namespace GostDiagramGenerator;

public static class StampHelper
{
    public static void ApplyForm1Dvi(SheetSpec sheet, ProjectConfig cfg, TextMetrics m, bool guirEspd)
    {
        string code = cfg.FormatDocCode("ДВИ", guirEspd);
        double codeW = m.MeasureWidth(code, 30.55) + 4;
        double box26W = m.MeasureWidth(code, 15.28) + 4;
        string topic = cfg.Topic;
        double topicW = m.MeasureWidth(topic, 15.28) + 4;

        sheet.TextOverrides["c27"] = (cfg.StudentLastName, null, null);
        sheet.TextOverrides["c29"] = (cfg.SupervisorLastName, null, null);
        sheet.TextOverrides["c38"] = (code, 1161.74 + (472.57 - codeW) / 2.0, codeW);
        sheet.TextOverrides["c39"] = (topic, 1161.74 + (275.66 - topicW) / 2.0, topicW);
        sheet.TextOverrides["c53"] = ("Лист", null, null);
        sheet.TextOverrides["c54"] = ("Листов 1", null, null);
        sheet.TextOverrides["c55"] = (cfg.GroupLabel, null, null);
        sheet.TextOverrides["c85"] = (code, 78.76 + (275.67 - box26W) / 2.0, box26W);
    }

    public static void ApplyForm1Dk(SheetSpec sheet, ProjectConfig cfg, TextMetrics m, int totalDkSheets, bool guirEspd)
    {
        string code = cfg.FormatDocCode("ДК", guirEspd);
        double codeW = m.MeasureWidth(code, 30.55) + 4;
        double box26W = m.MeasureWidth(code, 15.28) + 4;
        string topic = cfg.Topic;
        double topicW = m.MeasureWidth(topic, 15.28) + 4;

        sheet.TextOverrides["c27"] = (cfg.StudentLastName, null, null);
        sheet.TextOverrides["c29"] = (cfg.SupervisorLastName, null, null);
        sheet.TextOverrides["c38"] = (code, 1161.74 + (472.57 - codeW) / 2.0, codeW);
        sheet.TextOverrides["c39"] = (topic, 1161.74 + (275.66 - topicW) / 2.0, topicW);
        sheet.TextOverrides["c52"] = (totalDkSheets <= 1 ? "Лист" : "Лист 1", null, null);
        sheet.TextOverrides["c53"] = ($"Листов {Math.Max(1, totalDkSheets)}", null, null);
        sheet.TextOverrides["c54"] = (cfg.GroupLabel, null, null);
        sheet.TextOverrides["c84"] = (code, 78.76 + (275.67 - box26W) / 2.0, box26W);
    }

    public static void ApplyForm2aDk(SheetSpec sheet, ProjectConfig cfg, TextMetrics m, int sheetNumber, bool guirEspd)
    {
        string code = cfg.FormatDocCode("ДК", guirEspd);
        double codeW = m.MeasureWidth(code, 30.55) + 4;
        double box26W = m.MeasureWidth(code, 15.28) + 4;

        sheet.TextOverrides["c21"] = (code, 1161.74 + (433.19 - codeW) / 2.0, codeW);
        sheet.TextOverrides["c23"] = (sheetNumber.ToString(), null, null);
        sheet.TextOverrides["c46"] = (code, 78.76 + (275.67 - box26W) / 2.0, box26W);
    }
}
