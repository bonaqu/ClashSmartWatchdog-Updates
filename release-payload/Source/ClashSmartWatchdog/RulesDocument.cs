using System.Text;
using System.Text.Json.Nodes;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;

namespace ClashSmartWatchdog;

internal sealed class YamlTextDocument
{
    internal string Text { get; }
    internal YamlMappingNode Root { get; }
    internal YamlTextDocument(string text)
    {
        if (text.Length > 16 * 1024 * 1024) throw new InvalidDataException("Слишком большой YAML-файл.");
        Text = text;
        var stream = new YamlStream();
        stream.Load(new StringReader(text));
        if (stream.Documents.Count != 1 || stream.Documents[0].RootNode is not YamlMappingNode map)
            throw new InvalidDataException("Ожидается один YAML-документ с полями верхнего уровня.");
        Root = map;
    }
    internal static YamlNode? Get(YamlMappingNode map, string key) =>
        map.Children.TryGetValue(new YamlScalarNode(key), out var value) ? value : null;
    internal static string Scalar(YamlMappingNode map, string key) => (Get(map, key) as YamlScalarNode)?.Value ?? "";
    internal List<string> Sequence(string key)
    {
        var node = Get(Root, key);
        if (node is null || node is YamlScalarNode { Value: null or "" or "null" }) return [];
        if (node is not YamlSequenceNode sequence) throw new InvalidDataException($"{key}: нужен список строк.");
        return sequence.Children.Select(value => value is YamlScalarNode { Value: not null } scalar
            ? scalar.Value : throw new InvalidDataException($"{key}: элемент должен быть строкой.")).ToList();
    }
    internal string ReplaceSequence(string key, IEnumerable<string> values)
    {
        var lines = values.ToArray();
        if (Root.Style == YamlDotNet.Core.Events.MappingStyle.Flow)
        {
            var map = ToJson(); map[key] = new JsonArray(lines.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
            return map.ToJsonString(JsonOptions.Pretty);
        }
        var newline = Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var replacement = key + ":" + (lines.Length == 0 ? " []" + newline : newline +
            string.Join(newline, lines.Select(value => "  - '" + value.Replace("'", "''", StringComparison.Ordinal) + "'")) + newline);
        var keys = Root.Children.Keys.OfType<YamlScalarNode>().OrderBy(k => k.Start.Index).ToArray();
        var position = Array.FindIndex(keys, k => k.Value == key);
        if (position < 0) return Text.TrimEnd() + newline + replacement;
        int LineStart(int index) => Text.LastIndexOf('\n', Math.Max(0, index - 1)) + 1;
        var start = LineStart(checked((int)keys[position].Start.Index));
        var end = position + 1 < keys.Length ? LineStart(checked((int)keys[position + 1].Start.Index)) : Text.Length;
        return Text[..start] + replacement + Text[end..];
    }
    internal string ReplaceValue(string key, string yamlValue)
    {
        if (Root.Style == YamlDotNet.Core.Events.MappingStyle.Flow)
        {
            var map = ToJson(); map[key] = JsonNode.Parse(yamlValue);
            return map.ToJsonString(JsonOptions.Pretty);
        }
        var newline = Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var replacement = key + ": " + yamlValue + newline;
        var keys = Root.Children.Keys.OfType<YamlScalarNode>().OrderBy(k => k.Start.Index).ToArray();
        var position = Array.FindIndex(keys, k => k.Value == key);
        if (position < 0) return Text.TrimEnd() + newline + replacement;
        int Start(YamlScalarNode node) => Text.LastIndexOf('\n', Math.Max(0, checked((int)node.Start.Index) - 1)) + 1;
        return Text[..Start(keys[position])] + replacement + (position + 1 < keys.Length ? Text[Start(keys[position + 1])..] : "");
    }
    internal JsonObject ToJson()
    {
        var value = new DeserializerBuilder().WithAttemptingUnquotedStringTypeDeserialization().Build().Deserialize<object>(Text);
        static object? ConvertValue(object? value) => value switch
        {
            IDictionary<object, object> map => map.ToDictionary(kv => kv.Key.ToString() ?? "", kv => ConvertValue(kv.Value)),
            System.Collections.IList list => list.Cast<object?>().Select(ConvertValue).ToArray(),
            _ => value
        };
        return System.Text.Json.JsonSerializer.SerializeToNode(ConvertValue(value)) as JsonObject
            ?? throw new InvalidDataException("Неверный YAML-объект.");
    }
}

internal sealed record EditableRule(string Section, string Raw)
{
    internal string[] Parts
    {
        get { try { return Split(Raw).ToArray(); } catch (FormatException) { return Raw.Split(',', 3); } }
    }
    internal string Type => Parts.ElementAtOrDefault(0) ?? "";
    internal string Match => Type == "MATCH" ? "" : Parts.ElementAtOrDefault(1) ?? "";
    internal string Target => Parts.ElementAtOrDefault(Type == "MATCH" ? 1 : 2) ?? "";
    internal static List<string> Split(string text)
    {
        var result = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '(') depth++;
            else if (text[i] == ')') { if (--depth < 0) throw new FormatException("Лишняя закрывающая скобка."); }
            else if (text[i] == ',' && depth == 0) { result.Add(text[start..i].Trim()); start = i + 1; }
        }
        if (depth != 0) throw new FormatException("Незакрытая скобка в правиле.");
        result.Add(text[start..].Trim());
        return result;
    }
    internal string? Validate(IReadOnlySet<string>? targets = null)
    {
        if (Raw.Length > 8192 || Raw.Any(c => c is '\r' or '\n' or '\0')) return "Правило должно занимать одну строку.";
        try
        {
            var parts = Split(Raw).ToArray();
            if (parts.Length < (Type == "MATCH" ? 2 : 3) || parts.Any(string.IsNullOrWhiteSpace)) return "Заполни тип, условие и маршрут.";
            if (Type != Type.ToUpperInvariant()) return "Тип правила должен быть в верхнем регистре.";
            if (Section != "delete" && Type != "SUB-RULE" && targets is not null && !targets.Contains(Target)) return "Такой маршрут отсутствует в активном профиле.";
            if (Type == "DOMAIN-SUFFIX" && Match.StartsWith('.')) return "Суффикс домена указывается без начальной точки.";
            return null;
        }
        catch (FormatException ex) { return ex.Message; }
    }
}

internal sealed class RulesDocument
{
    internal const int MaximumRules = 20000;
    internal static readonly string[] Sections = ["prepend", "append", "delete"];
    internal List<EditableRule> Rules { get; } = [];
    internal string OriginalText { get; }
    internal RulesDocument(string text) : this(new YamlTextDocument(text)) { }

    private RulesDocument(YamlTextDocument yaml)
    {
        OriginalText = yaml.Text;
        foreach (var section in Sections)
            Rules.AddRange(yaml.Sequence(section).Select(raw => new EditableRule(section, raw)));
        if (Rules.Count > MaximumRules) throw new InvalidDataException("В одном overlay поддерживается до 20 000 правил.");
    }

    private RulesDocument(string original, IEnumerable<EditableRule> rules)
    {
        OriginalText = original;
        Rules.AddRange(rules);
    }
    internal RulesDocument Snapshot() => new(OriginalText, Rules);

    // Loading an existing Verge document must tolerate empty overlays and keep
    // unrelated metadata. Importing a replacement must positively identify the
    // overlay format and must never copy foreign profile settings into it.
    internal RulesDocument Import(string text, IReadOnlySet<string>? targets)
    {
        var yaml = new YamlTextDocument(text);
        if (!Sections.Any(key => YamlTextDocument.Get(yaml.Root, key) is YamlSequenceNode) ||
            YamlTextDocument.Get(yaml.Root, "rules") != null)
            throw new InvalidDataException("Выберите файл пользовательских правил с секциями prepend, append или delete. Полный профиль с rules не подходит.");
        var existing = new YamlTextDocument(OriginalText);
        foreach (var pair in yaml.Root.Children)
        {
            if (pair.Key is not YamlScalarNode { Value: string key })
                throw new InvalidDataException("Неверное имя секции YAML.");
            if (!Sections.Contains(key, StringComparer.Ordinal))
            {
                if (YamlTextDocument.Get(existing.Root, key) is YamlNode previous && pair.Value.Equals(previous)) continue;
                throw new InvalidDataException("Обнаружена посторонняя секция. Оставьте только prepend, append и delete.");
            }
            if (pair.Value is not YamlSequenceNode)
                throw new InvalidDataException($"Для {key} нужен список. Пустую секцию обозначьте [].");
        }
        var parsed = new RulesDocument(yaml);
        for (var i = 0; i < parsed.Rules.Count; i++)
            if (parsed.Rules[i].Validate(targets) is string error)
                throw new InvalidDataException($"Строка {i + 1}. {error}");
        return new RulesDocument(OriginalText, parsed.Rules);
    }

    // Count duplicate rows separately. A section change counts as removal and
    // addition, while a reorder is visible even if the two multisets are equal.
    internal string ChangesTo(RulesDocument next)
    {
        static List<EditableRule> Surplus(List<EditableRule> rows, List<EditableRule> other)
        {
            var counts = other.CountBy(rule => rule).ToDictionary(pair => pair.Key, pair => pair.Value);
            var result = new List<EditableRule>();
            foreach (var rule in rows)
                if (counts.GetValueOrDefault(rule) > 0) counts[rule]--;
                else result.Add(rule);
            return result;
        }
        static string Short(EditableRule row) =>
            $"{row.Section} · " + (row.Raw.Length <= 120 ? row.Raw : row.Raw[..117] + "…");
        var added = Surplus(next.Rules, Rules);
        var removed = Surplus(Rules, next.Rules);
        var lines = new List<string> { $"Добавлено {added.Count} · Удалено {removed.Count} · Всего {next.Rules.Count}" };
        if (added.Count == 0 && removed.Count == 0)
        {
            var at = -1;
            for (var i = 0; i < Rules.Count; i++)
                if (Rules[i] != next.Rules[i]) { at = i; break; }
            lines.Add(at < 0 ? "Список и порядок правил совпадают." :
                $"Изменён порядок. Строка {at + 1}\r\n− {Short(Rules[at])}\r\n+ {Short(next.Rules[at])}");
        }
        else
        {
            lines.AddRange(removed.Take(3).Select(rule => "− " + Short(rule)));
            lines.AddRange(added.Take(3).Select(rule => "+ " + Short(rule)));
            if (added.Count > 3 || removed.Count > 3) lines.Add("Показано до трёх примеров каждого изменения.");
        }
        return string.Join("\r\n", lines);
    }

    // Compare against the actual merged and script-transformed order. Unknown
    // conditions before an explicit match make the final route indeterminate.
    internal string Preview(string value, IReadOnlyList<string> effective)
    {
        bool process = value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        bool? Match(string[] fields)
        {
            var kind = fields[0];
            if (fields.Length != (kind == "MATCH" ? 2 : 3) || fields.Any(string.IsNullOrWhiteSpace))
                return null;
            var match = fields[1];
            return kind switch
            {
                "MATCH" => true,
                "PROCESS-NAME" when process => value.Equals(match, StringComparison.OrdinalIgnoreCase),
                "DOMAIN" when !process => value.Equals(match, StringComparison.OrdinalIgnoreCase),
                "DOMAIN-SUFFIX" when !process => value.Equals(match, StringComparison.OrdinalIgnoreCase) ||
                    value.EndsWith("." + match, StringComparison.OrdinalIgnoreCase),
                "DOMAIN-KEYWORD" when !process => value.Contains(match, StringComparison.OrdinalIgnoreCase),
                _ => null
            };
        }
        var appends = Rules.Where(rule => rule.Section == "append" && Match(rule.Parts) == true)
            .Select(rule => rule.Raw).ToHashSet(StringComparer.Ordinal);
        string? uncertain = null, first = null;
        int appendAt = -1, firstAt = -1;
        bool duplicate = false;
        for (var i = 0; i < effective.Count; i++)
        {
            if (appends.Contains(effective[i]))
            {
                if (appendAt < 0) appendAt = i;
                else if (effective[i] == effective[appendAt]) duplicate = true;
            }
            if (firstAt >= 0) continue;
            var parts = new EditableRule("effective", effective[i]).Parts;
            var matches = Match(parts);
            if (matches == false) continue;
            var type = parts[0];
            if (matches is null || parts[type == "MATCH" ? 1 : 2] == "PASS")
            {
                uncertain ??= $"№{i + 1} {type}";
                continue;
            }
            var target = parts[type == "MATCH" ? 1 : 2];
            first = $"№{i + 1} {type} → {target}" + (type == "MATCH" ? "" : $" ({parts[1]})");
            firstAt = i;
            if (appends.Count == 0) break;
        }
        var detail = duplicate ? " · строка append встречается несколько раз" :
            firstAt >= 0 && appendAt > firstAt ? $" · раньше строки append №{appendAt + 1}" :
            appends.Count > 0 && appendAt < 0 ? " · строка append отсутствует в итоговом списке" : "";
        var candidate = first ?? "Явных совпадений нет";
        return uncertain == null ? $"По порядку правил · {candidate}{detail}" :
            $"Маршрут не подтверждён · {uncertain} требует данных соединения. {candidate}{detail}. Сверьте в «Соединениях».";
    }

    internal string Serialize()
    {
        var text = OriginalText;
        foreach (var section in Sections)
            text = new YamlTextDocument(text).ReplaceSequence(section, Rules.Where(r => r.Section == section).Select(r => r.Raw));
        return text;
    }
    internal IEnumerable<string> Analyze(IReadOnlySet<string>? targets = null)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < Rules.Count; i++)
        {
            var rule = Rules[i];
            if (rule.Validate(targets) is string error) yield return $"Строка {i + 1}: {error}";
            else if (!seen.Add(rule.Section + "\0" + rule.Raw)) yield return $"Строка {i + 1}: повтор правила.";
        }
    }
    internal static bool RunSelfTest()
    {
        const string input = "# retained\ncustom: keep\nprepend:\n  - 'PROCESS-NAME,NVIDIA app.exe,DIRECT'\n  - 'DOMAIN-SUFFIX,example.com,VPN'\nappend: []\ndelete: []\n";
        var document = new RulesDocument(input);
        document.Rules.Add(new EditableRule("append", "AND,((NETWORK,udp),(DST-PORT,443)),REJECT"));
        var roundTrip = new RulesDocument(document.Serialize());
        if (!roundTrip.Rules.SequenceEqual(document.Rules) || !document.Serialize().Contains("custom: keep", StringComparison.Ordinal)) return false;
        if (roundTrip.Rules[2].Target != "REJECT") return false;
        if (new EditableRule("prepend", "DOMAIN-SUFFIX,a.com,missing").Validate(new HashSet<string> { "DIRECT" }) is null) return false;
        var quoted = new RulesDocument("prepend: ['PROCESS-NAME,O''Brien.exe,DIRECT']\nappend: []\ndelete: []\n");
        return new RulesDocument(quoted.Serialize()).Rules[0].Raw == "PROCESS-NAME,O'Brien.exe,DIRECT";
    }
}
