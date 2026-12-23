using System.Text.Json;
using System.Text.RegularExpressions;

namespace GostDiagramGenerator;

public sealed class DkModel
{
    public List<DkSheetSpec> Sheets { get; set; } = new();
}

public sealed class DkSheetSpec
{
    public string Title { get; set; } = "";
    public List<DkTypeSpec> Types { get; set; } = new();
    public List<DkRelationSpec> Relations { get; set; } = new();
}

public sealed class DkTypeSpec
{
    public string Name { get; set; } = "";
    public string Namespace { get; set; } = "";
    public string? Stereotype { get; set; }
    public bool IsEnum { get; set; }
    public bool IsAbstract { get; set; }
    public List<string> Attributes { get; set; } = new();
    public List<string> Methods { get; set; } = new();
    public List<string> BaseTypes { get; set; } = new();
}

public sealed class DkRelationSpec
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Type { get; set; } = "use"; // inherit | realize | association | use
    public string? Label { get; set; }
}

public static class CSharpAstScanner
{
    public static DkModel LoadJson(string path)
    {
        string json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<DkModel>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        }) ?? new DkModel();
    }

    public static DkModel ScanDirectory(string rootDir, int maxTypesPerSheet = 8)
    {
        var files = Directory.EnumerateFiles(rootDir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"\\(bin|obj|\.vs|Migrations)\\", RegexOptions.IgnoreCase))
            .Where(f => !f.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) &&
                        !f.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase) &&
                        !f.EndsWith("AssemblyInfo.cs", StringComparison.OrdinalIgnoreCase) &&
                        !f.EndsWith(".xaml.cs", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f)
            .ToList();

        var types = new List<DkTypeSpec>();
        var rawBodies = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var file in files)
        {
            string code = StripCommentsAndStrings(File.ReadAllText(file));
            string ns = ExtractNamespace(code);

            foreach (var match in TypeDeclRegex().Matches(code).Cast<Match>())
            {
                string mods = match.Groups["mods"].Value;
                string kind = match.Groups["kind"].Value;
                string name = match.Groups["name"].Value;
                string basesRaw = match.Groups["bases"].Value;

                int openBrace = match.Index + match.Length - 1;
                if (openBrace >= code.Length || code[openBrace] != '{') continue;
                int closeBrace = FindMatchingBrace(code, openBrace);
                if (closeBrace < 0) continue;
                string body = code.Substring(openBrace + 1, closeBrace - openBrace - 1);

                bool isEnum = kind == "enum";
                bool isInterface = kind == "interface";
                bool isStatic = Regex.IsMatch(mods, @"\bstatic\b");
                bool isAbstract = Regex.IsMatch(mods, @"\babstract\b");

                string? stereotype = isInterface ? "<<interface>>"
                    : isEnum ? "<<enumeration>>"
                    : isStatic ? "<<utility>>"
                    : isAbstract ? "<<abstract>>"
                    : kind == "record" ? "<<record>>"
                    : kind == "struct" ? "<<struct>>"
                    : null;

                var typeSpec = new DkTypeSpec
                {
                    Name = name,
                    Namespace = ns,
                    Stereotype = stereotype,
                    IsEnum = isEnum,
                    IsAbstract = isAbstract
                };

                if (!string.IsNullOrWhiteSpace(basesRaw))
                {
                    foreach (var b in basesRaw.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        string bn = CleanTypeName(b);
                        if (bn.Length > 0 && bn != "IDisposable" && bn != "INotifyPropertyChanged" && bn != "ObservableObject")
                            typeSpec.BaseTypes.Add(bn);
                        else if (bn == "ObservableObject")
                            typeSpec.BaseTypes.Add(bn);
                    }
                }

                if (isEnum)
                {
                    foreach (var em in EnumMemberRegex().Matches(body).Cast<Match>())
                    {
                        string val = em.Groups["name"].Value;
                        if (val.Length > 0 && typeSpec.Attributes.Count < 10)
                            typeSpec.Attributes.Add(val);
                    }
                }
                else
                {
                    ExtractMembers(body, isInterface, typeSpec);
                }

                types.Add(typeSpec);
                rawBodies[name] = body;
            }
        }

        // Deduplicate by name (keep richest declaration for partial classes)
        var byName = types
            .GroupBy(t => t.Name, StringComparer.Ordinal)
            .Select(g => g.OrderByDescending(x => x.Attributes.Count + x.Methods.Count).First())
            .ToList();

        var knownNames = new HashSet<string>(byName.Select(t => t.Name), StringComparer.Ordinal);
        var ifaceNames = new HashSet<string>(byName.Where(t => t.Stereotype == "<<interface>>").Select(t => t.Name), StringComparer.Ordinal);

        // Extract relations between discovered types
        var relations = new List<DkRelationSpec>();
        var seenRel = new HashSet<string>(StringComparer.Ordinal);
        void AddRel(string from, string to, string type, string? label = null)
        {
            if (from == to || !knownNames.Contains(from) || !knownNames.Contains(to)) return;
            string key = $"{from}|{to}|{type}";
            if (seenRel.Add(key))
                relations.Add(new DkRelationSpec { From = from, To = to, Type = type, Label = label });
        }

        foreach (var t in byName)
        {
            foreach (var b in t.BaseTypes)
            {
                bool isRealize = ifaceNames.Contains(b) || (b.Length > 1 && b[0] == 'I' && char.IsUpper(b[1]));
                AddRel(t.Name, b, isRealize ? "realize" : "inherit");
            }

            if (!t.IsEnum && rawBodies.TryGetValue(t.Name, out string? body))
            {
                foreach (var target in knownNames)
                {
                    if (target == t.Name) continue;
                    // Attribute/property reference -> association
                    if (t.Attributes.Any(a => Regex.IsMatch(a, $@"\b{Regex.Escape(target)}\b")))
                    {
                        bool isCol = t.Attributes.Any(a =>
                            Regex.IsMatch(a, $@"(List|Collection|Enumerable|Array|HashSet|Dictionary)<[^>]*\b{Regex.Escape(target)}\b"));
                        AddRel(t.Name, target, "association", isCol ? "0..*" : "1");
                    }
                    // Body usage -> <<use>>
                    else if (Regex.IsMatch(body, $@"\b{Regex.Escape(target)}\b"))
                    {
                        AddRel(t.Name, target, "use", "<<use>>");
                    }
                }
            }
        }

        // Group into sheets by namespace (capped at maxTypesPerSheet)
        var model = new DkModel();
        var groups = byName.GroupBy(t => string.IsNullOrWhiteSpace(t.Namespace) ? "Общие классы" : t.Namespace)
            .OrderBy(g => GetLayerOrder(g.Key))
            .ThenBy(g => g.Key);

        foreach (var g in groups)
        {
            var list = g.OrderByDescending(t => t.Stereotype == "<<interface>>")
                        .ThenByDescending(t => t.IsEnum)
                        .ThenBy(t => t.Name)
                        .ToList();
            int chunkIdx = 0;
            for (int i = 0; i < list.Count; i += maxTypesPerSheet)
            {
                var chunk = list.Skip(i).Take(maxTypesPerSheet).ToList();
                var chunkNames = new HashSet<string>(chunk.Select(x => x.Name), StringComparer.Ordinal);
                chunkIdx++;
                string title = list.Count > maxTypesPerSheet ? $"Пакет: {g.Key} (ч. {chunkIdx})" : $"Пакет: {g.Key}";
                model.Sheets.Add(new DkSheetSpec
                {
                    Title = title,
                    Types = chunk,
                    Relations = relations.Where(r => chunkNames.Contains(r.From) && chunkNames.Contains(r.To)).ToList()
                });
            }
        }

        if (model.Sheets.Count == 0)
            model.Sheets.Add(new DkSheetSpec { Title = "Классы проекта (типы не найдены)" });

        return model;
    }

    private static int GetLayerOrder(string ns)
    {
        string low = ns.ToLowerInvariant();
        if (low.Contains("model") || low.Contains("domain") || low.Contains("entit")) return 0;
        if (low.Contains("data") || low.Contains("repo") || low.Contains("db")) return 1;
        if (low.Contains("service") || low.Contains("core") || low.Contains("logic")) return 2;
        if (low.Contains("viewmodel") || low.Contains("presenter") || low.Contains("controller")) return 3;
        if (low.Contains("view") || low.Contains("ui") || low.Contains("converter")) return 4;
        return 5;
    }

    private static void ExtractMembers(string body, bool isInterface, DkTypeSpec spec)
    {
        // Only inspect top-level members inside the class body (depth == 0)
        int depth = 0;
        var topLevel = new System.Text.StringBuilder();
        foreach (char ch in body)
        {
            if (ch == '{') { if (depth == 0) topLevel.Append(" { } "); depth++; continue; }
            if (ch == '}') { depth = Math.Max(0, depth - 1); continue; }
            if (depth == 0) topLevel.Append(ch);
        }
        string clean = topLevel.ToString();

        // Properties & fields
        foreach (var pm in PropRegex().Matches(clean).Cast<Match>())
        {
            string vis = isInterface ? "+" : VisSymbol(pm.Groups["vis"].Value);
            string type = pm.Groups["type"].Value.Trim();
            string name = pm.Groups["name"].Value;
            if (IsKeyword(name) || type.Contains('(') || name == spec.Name) continue;
            string line = $"{vis} {name} : {ShortenType(type)}";
            if (spec.Attributes.Count < 9 && !spec.Attributes.Contains(line))
                spec.Attributes.Add(Truncate(line, 36));
        }

        // Methods
        foreach (var mm in MethodRegex().Matches(clean).Cast<Match>())
        {
            string vis = isInterface ? "+" : VisSymbol(mm.Groups["vis"].Value);
            string ret = ShortenType(mm.Groups["ret"].Value.Trim());
            string name = mm.Groups["name"].Value;
            if (name == spec.Name || IsKeyword(name) || ret is "return" or "new" or "throw" or "if" or "for" or "while" or "foreach") continue;
            string pRaw = Regex.Replace(mm.Groups["params"].Value.Trim(), @"\s+", " ");
            if (pRaw.Length > 14) pRaw = "...";
            string line = $"{vis} {name}({pRaw}) : {ret}";
            if (spec.Methods.Count < 9 && !spec.Methods.Contains(line))
                spec.Methods.Add(Truncate(line, 38));
        }
    }

    private static string VisSymbol(string vis) => vis.Trim() switch
    {
        "public" => "+",
        "protected" => "#",
        "internal" => "~",
        _ => "-"
    };

    private static string CleanTypeName(string raw)
    {
        string s = raw.Trim();
        int lt = s.IndexOf('<');
        if (lt > 0) s = s[..lt];
        int dot = s.LastIndexOf('.');
        if (dot >= 0) s = s[(dot + 1)..];
        return s.Trim();
    }

    private static string ShortenType(string raw)
    {
        string s = Regex.Replace(raw, @"\s+", " ").Trim();
        return s.Length > 22 ? s[..21] + "…" : s;
    }

    private static string Truncate(string s, int max) => s.Length > max ? s[..(max - 1)] + "…" : s;

    private static bool IsKeyword(string name) => name is
        "get" or "set" or "init" or "value" or "where" or "if" or "else" or "for" or "foreach" or
        "while" or "switch" or "return" or "new" or "using" or "namespace" or "class" or "var" or "this";

    private static string ExtractNamespace(string code)
    {
        var m = Regex.Match(code, @"\bnamespace\s+([A-Za-z_][A-Za-z0-9_.]*)");
        return m.Success ? m.Groups[1].Value : "";
    }

    private static int FindMatchingBrace(string code, int openIdx)
    {
        int depth = 0;
        for (int i = openIdx; i < code.Length; i++)
        {
            if (code[i] == '{') depth++;
            else if (code[i] == '}')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static string StripCommentsAndStrings(string code)
    {
        // Replace block comments, line comments, attributes, and string literals while keeping structure
        code = Regex.Replace(code, @"/\*[\s\S]*?\*/", " ");
        code = Regex.Replace(code, @"//[^\r\n]*", " ");
        code = Regex.Replace(code, @"@""(?:[^""]|"""")*""", "\"\"");
        code = Regex.Replace(code, @"\$?""(?:\\.|[^""\\])*""", "\"\"");
        code = Regex.Replace(code, @"'(?:\\.|[^'\\])'", "''");
        code = Regex.Replace(code, @"\[[^\[\]\r\n]*\]", " ");
        return code;
    }

    private static Regex TypeDeclRegex() => new(
        @"(?<mods>(?:(?:public|internal|private|protected|static|abstract|sealed|partial|readonly)\s+)*)(?<kind>class|interface|enum|record|struct)\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)(?:<[^>]+>)?(?:\s*:\s*(?<bases>[^{;]+?))?\s*\{",
        RegexOptions.Compiled);

    private static Regex EnumMemberRegex() => new(
        @"(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*(?:=\s*[^,}]+)?\s*(?:,|$)",
        RegexOptions.Compiled);

    private static Regex PropRegex() => new(
        @"(?:(?<vis>public|private|protected|internal)\s+)(?:(?:static|readonly|required|virtual|override|new|abstract)\s+)*(?<type>[A-Za-z_][A-Za-z0-9_<>,?\[\]\s]*?)\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*(?:\{|;|=)",
        RegexOptions.Compiled);

    private static Regex MethodRegex() => new(
        @"(?:(?<vis>public|private|protected|internal)\s+)?(?:(?:static|async|virtual|override|new|abstract|extern)\s+)*(?<ret>[A-Za-z_][A-Za-z0-9_<>.,?\s\[\]()]+?)\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*(?:<[^>]+>)?\s*\((?<params>[^)]*)\)\s*(?:\{|;|=>)",
        RegexOptions.Compiled);
}
