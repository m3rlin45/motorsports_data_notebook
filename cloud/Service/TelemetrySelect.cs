using System.Text.RegularExpressions;

namespace InfernoCloud.Service;

public sealed partial record TelemetryQuery
{
    // The relation owns the only statement that can read its inputs.
    // An allowed join has one row at most on the right for each key.
    private const string LapFields = "session_id lap_num stint_id stint_uuid start_ms end_ms lap_type car vehicle layout_id";
    private const string Native = "session_id stint_uuid recording_id channel ord tick_ms t_session_ms utc lap_num invalid";
    private static readonly Dictionary<string, string> Fields = new()
    {
        ["recordings"] = "session_id recording_id vehicle car layout_id offset_ms fingerprint",
        ["catalog"] = "session_id recording_id channel key interpolate units type",
        ["circuits"] = "session_id layout_id surveyed ver fingerprint ds_m stations length_m scale provenance licence gates",
        ["verdicts"] = "session_id recording_id verdict outside_windows",
        ["stints"] = "session_id stint_uuid pit_out_utc pit_in_utc pit_out_ms pit_in_ms",
        ["pit_events"] = "session_id stint_uuid event_type t_session_ms utc",
        ["crossings"] = "session_id stint_uuid lap_num t_session_ms",
        ["laps"] = LapFields,
        ["lap_figures"] = "session_id stint_uuid lap_num lap_ms speed_min_ms speed_max_ms speed_mean_ms speed_count motion_status " + DynamicsFields,
        ["corner_figures"] = "session_id stint_uuid lap_num corner " + TireFields,
        ["samples_raw"] = Native + " f i units",
        ["samples"] = Native + " raw_name value unit",

    };

    private const string Name = "[a-z_][a-z0-9_]*";
    private const string Column = @"(?<column>(?:(?:COUNT|MIN|MAX|AVG|SUM)\((?:\*|" + Name + @")\)|" + Name + @")(?: AS [a-z][a-z0-9_]{0,30})?)";
    private const string Predicate = "(?<key>" + Name + @") *(?<op><=|>=|!=|=|<|>) *(?:'(?<text>[^']+)'|(?<text>-?[0-9]+(?:\.[0-9]+)?))";
    private const string Sort = "(?<sort>" + Name + "(?: (?:ASC|DESC))?)";
    private static readonly Regex Projection = new(
        $"^SELECT (?:\\*|{Column}(?: *, *{Column})*) FROM (?<source>{Name})"
        + $@"(?: JOIN (?<target>laps|stints) USING *\((?<keys>[a-z_, ]+)\))?"
        + $"(?: WHERE {Predicate}(?: AND {Predicate})*)?"
        + $"(?: GROUP BY (?<group>{Name})(?: *, *(?<group>{Name}))*)?"
        + $"(?: ORDER BY {Sort}(?: *, *{Sort})*)?(?: LIMIT (?<limit>[0-9]{{1,5}}))?$",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private string? Select(string sql)
    {
        if (sql == "SELECT * FROM laps") return "SELECT * FROM laps";
        var match = Projection.Match(sql);
        if (!match.Success) return null;
        string Part(string name) => match.Groups[name].Value;
        string[] All(string name) => match.Groups[name].Captures.Select(c => c.Value).ToArray();
        var source = Part("source");
        bool engineering = EngineeringFields.TryGetValue(source, out var columns);
        if (columns == null && !Fields.TryGetValue(source, out columns)) return null;
        var relations = source switch
        {
            "lap_figures" => Relations + ", " + Dynamics,
            "corner_figures" => Relations + ", " + Tires,
            "samples" or "samples_raw" or "catalog" => Relations,
            _ => Metadata
        };
        if (engineering) relations += ", " + Engineering;
        if (source == "circuits") relations += ", " + Circuits;
        if (sql == $"SELECT * FROM {source}" && (engineering || source is "catalog" or "recordings" or "verdicts" or "circuits"))
            return $", {relations}\nSELECT * FROM {source}";
        var table = source;
        var fields = columns.Split(' ').ToHashSet(StringComparer.Ordinal);
        if (Part("target") is { Length: > 0 } target)
        {
            var keys = target == "laps" ? "session_id,lap_num" : "session_id,stint_uuid";
            if (Part("keys").Replace(" ", "") != keys || !keys.Split(',').All(fields.Contains)
                || target == source) return null;
            table += $" JOIN {target} USING ({keys})";
            var right = Fields[target].Split(' ').Except(keys.Split(','));
            foreach (var field in right)
                if (!fields.Add(field)) fields.Remove(field); // Ambiguous outside USING.
        }

        var filters = new List<string>();
        var keysToMatch = All("key");
        if (keysToMatch.Length > 12) return null;
        for (var i = 0; i < keysToMatch.Length; i++)
        {
            var key = keysToMatch[i];
            if (!fields.Contains(key)) return null;
            var rhs = $"JSON_VALUE(@terms, '$[{i}]')";
            if (sql[match.Groups["text"].Captures[i].Index - 1] != '\'')
                rhs = $"CAST({rhs} AS FLOAT64)";
            filters.Add($"{key} {match.Groups["op"].Captures[i].Value} {rhs}");
        }

        var groups = All("group");
        var names = new HashSet<string>(StringComparer.Ordinal);
        var scalar = new HashSet<string>(StringComparer.Ordinal);
        var projected = new List<string>();
        var requested = All("column");
        if (requested.Length == 0) requested = fields.ToArray();
        foreach (var expression in requested)
        {
            var pair = expression.Split(" AS ");
            var args = pair[0].TrimEnd(')').Split('(');
            var field = args[^1];
            if (!fields.Contains(field) && pair[0] != "COUNT(*)") return null;
            if (args[0] is "AVG" or "SUM" && field is not ("f" or "i" or "value" or "lap_ms"
                or "speed_count" or "speed_min_ms" or "speed_max_ms" or "speed_mean_ms" or "t_session_ms")
                && !DynamicsFields.Split(' ').Contains(field) && !TireFields.Split(' ').Contains(field)) return null;
            if (args.Length == 1) scalar.Add(field);
            var alias = pair.Length == 2 ? pair[1] : args.Length == 1 ? field
                : args[0].ToLowerInvariant() + (field == "*" ? "" : "_" + field);
            if (!names.Add(alias)) return null;
            projected.Add(pair.Length == 1 && args.Length == 1 ? field : $"{pair[0]} AS `{alias}`");
        }
        var sorting = All("sort");
        if (groups.Length > 8 || groups.Distinct().Count() != groups.Length || match.Groups["column"].Captures.Count > 24 || sorting.Length > 4 || sorting.Any(k => !names.Contains(k.Split(' ')[0]))) return null;
        if ((groups.Length > 0 || scalar.Count != projected.Count) && !scalar.SetEquals(groups)) return null;
        var limit = Part("limit") == "" ? 0 : int.Parse(Part("limit"), System.Globalization.CultureInfo.InvariantCulture);
        if (limit > 10000 || limit == 0 && (source != "laps" || Part("limit") != "")) return null;
        if (source is "samples" or "samples_raw" or "lap_figures" or "corner_figures" && Sessions is not { Length: > 0 and <= 64 }) return null;

        return $", {relations}\nSELECT {string.Join(", ", projected)} FROM {table}"
            + (filters.Count == 0 ? "" : " WHERE " + string.Join(" AND ", filters))
            + (groups.Length == 0 ? "" : " GROUP BY " + string.Join(", ", groups))
            + (sorting.Length == 0 ? "" : " ORDER BY " + string.Join(", ", sorting))
            + (limit == 0 ? "" : $" LIMIT {limit}");
    }
}
