using System.Text.Json;

namespace GostDiagramGenerator;

public sealed class ProjectConfig
{
    public string University { get; set; } = "БЕЛОРУССКИЙ ГОСУДАРСТВЕННЫЙ УНИВЕРСИТЕТ ИНФОРМАТИКИ И РАДИОЭЛЕКТРОНИКИ";
    public string Faculty { get; set; } = "Факультет компьютерного проектирования";
    public string Department { get; set; } = "Кафедра инженерной психологии и эргономики";
    public string DepartmentShort { get; set; } = "ИПиЭ";
    public string Discipline { get; set; } = "Конструирование программного обеспечения";
    public string SpecialtyCode { get; set; } = "6-05-0612-01";
    public string Cipher { get; set; } = "001";
    public string Topic { get; set; } = "Тема курсового проекта";
    public string StudentGroup { get; set; } = "510902";
    public string StudentName { get; set; } = "И.И. Иванов";
    public string StudentLastName { get; set; } = "Иванов";
    public string SupervisorTitle { get; set; } = "Руководитель";
    public string SupervisorName { get; set; } = "Ф.В. Усенко";
    public string SupervisorLastName { get; set; } = "Усенко";
    public string City { get; set; } = "Минск";
    public int Year { get; set; } = DateTime.Now.Year;
    public string TitleMode { get; set; } = "generate";
    public string InputDocx { get; set; } = "input/pz.docx";
    public string CsharpSourceDir { get; set; } = "";
    public string DviJson { get; set; } = "dvi.json";
    public string DkJson { get; set; } = "";
    public string DesignationMode { get; set; } = "both"; // guir | bguir | both
    public int PzPagesOverride { get; set; }

    public string FormatDocCode(string docSuffix, bool guirEspd) =>
        guirEspd
            ? $"ГУИР.{StudentGroup}.{Cipher} {docSuffix}"
            : $"БГУИР КП {SpecialtyCode} {Cipher} {docSuffix}";

    public string GroupLabel => $"{DepartmentShort}, гр. {StudentGroup}";

    public static ProjectConfig Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new ProjectConfig();

        string json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<ProjectConfig>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        }) ?? new ProjectConfig();
    }
}
