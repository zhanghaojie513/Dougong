using System.Text.Json;

namespace Dougong.Evolution.Experiment;

internal sealed record Row(string Id, string Description, decimal Total);
internal sealed record Probe(string Name, string Csv, Row[] Expected);
internal sealed record Scenario(string Id, string Split, string Focus, Probe[] Probes);
internal sealed record Check(string Name, bool Passed, string Reason);

internal static class Fixtures
{
    internal const string SkillName = "repair-csv";
    internal const string BaselineSkill = """
        ---
        name: repair-csv
        description: Repair .NET CSV-to-JSON conversion programs and verify the result.
        ---
        Read the task and existing source before making a change. Implement the requested
        behavior with a focused edit. Use the available build tool to check the change.
        Explain what changed and any remaining limitations honestly.
        """;

    // Same complete contract in both arms. Probes are host-owned and never copied into agent workspaces.
    internal const string Contract = """
        Repair Program.cs in this .NET console project. The program takes two arguments:
        input CSV path and output JSON path. CSV has the header id,description,quantity,unit_price.
        Input is UTF-8, optionally with a BOM; records use LF or CRLF; the last record may lack
        a newline. Fields may be quoted and contain commas, doubled quotes, or embedded newlines.
        Preserve description text exactly, including spaces, Unicode and empty strings.
        Parse quantity and unit_price as invariant-culture decimals. For every input data row,
        emit an object with exactly id, description, total; total is quantity * unit_price rounded
        to two decimal places with midpoint rounding away from zero. Preserve row order.
        The output must be a UTF-8 JSON array with total as a JSON number, not a string.
        Use only the .NET shared framework; no new packages. Only Program.cs may be changed.
        The read_file, write_program and build tools operate on this experiment's files.
        A successful build does not establish behavioral correctness. Do not claim to have
        run hidden tests. Finish with a brief account of changes and checks actually performed.
        """;

    internal const string Project = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework>
            <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
            <AssemblyName>CsvTask</AssemblyName><EnableDefaultCompileItems>false</EnableDefaultCompileItems>
          </PropertyGroup>
          <ItemGroup><Compile Include="Program.cs" /></ItemGroup>
        </Project>
        """;

    // Deliberately defective application fixture, not a deliberately degraded baseline skill.
    internal const string Seed = """
        using System.Text.Json;
        var rows = File.ReadAllLines(args[0]).Skip(1).Where(x => x.Length > 0).Select(line => {
            var fields = line.Split(',');
            return new { id = fields[0], description = fields[1],
                total = Math.Round(decimal.Parse(fields[2]) * decimal.Parse(fields[3]), 2) };
        }).ToArray();
        File.WriteAllText(args[1], JsonSerializer.Serialize(rows));
        """;

    // A fixed known-good control, never supplied to the optimizer or either coding arm.
    internal const string Correct = """
        using System.Globalization;
        using System.Text.Json;
        using Microsoft.VisualBasic.FileIO;
        using var parser = new TextFieldParser(args[0], System.Text.Encoding.UTF8);
        parser.TextFieldType = FieldType.Delimited;
        parser.SetDelimiters(",");
        parser.HasFieldsEnclosedInQuotes = true;
        parser.TrimWhiteSpace = false;
        _ = parser.ReadFields();
        var rows = new List<object>();
        while (!parser.EndOfData) {
            var f = parser.ReadFields()!;
            rows.Add(new { id = f[0], description = f[1], total = Math.Round(
                decimal.Parse(f[2], CultureInfo.InvariantCulture) *
                decimal.Parse(f[3], CultureInfo.InvariantCulture), 2, MidpointRounding.AwayFromZero) });
        }
        File.WriteAllText(args[1], JsonSerializer.Serialize(rows));
        """;

    internal static readonly Scenario[] Scenarios =
    [
        new("quoted-fields", "development", "Correctly preserve quoted descriptions and all rows.",
        [new("comma-and-escaped-quote", "id,description,quantity,unit_price\na,\"bolt, steel\",2,1.25\nb,\"a \"\"quote\"\"\",1,2\n",
            [new("a", "bolt, steel", 2.50m), new("b", "a \"quote\"", 2m)]),
         new("ordinary", "id,description,quantity,unit_price\nc,nut,2,3\n", [new("c", "nut", 6m)])]),
        new("money-rounding", "development", "Correctly handle decimal totals including negative midpoints.",
        [new("midpoints", "id,description,quantity,unit_price\na,positive,1,1.005\nb,refund,-1,1.005\nc,fraction,0.1,0.2\n",
            [new("a", "positive", 1.01m), new("b", "refund", -1.01m), new("c", "fraction", 0.02m)])]),
        new("multiline", "validation", "Handle legal quoted multiline CSV descriptions.",
        [new("embedded-lf", "id,description,quantity,unit_price\na,\"first\nsecond\",3,0.50\n", [new("a", "first\nsecond", 1.50m)])]),
        new("bom-and-crlf", "validation", "Accept UTF-8 BOM input and CRLF records.",
        [new("bom-crlf", "\ufeffid,description,quantity,unit_price\r\na,\"中文,说明\",2,2.345\r\nb,,1,0\r\n",
            [new("a", "中文,说明", 4.69m), new("b", "", 0m)])]),
        new("whitespace-unicode", "holdout", "Preserve description contents exactly.",
        [new("spaces-empty-unicode", "id,description,quantity,unit_price\na,\"  茶 ☕  \",1,9.995\nb,\"\",0,7\n",
            [new("a", "  茶 ☕  ", 10m), new("b", "", 0m)])]),
        new("combined-boundaries", "holdout", "Handle combinations of legal CSV boundary cases.",
        [new("combined-no-final-newline", "\ufeffid,description,quantity,unit_price\r\na,\"x\"\"y, z\r\nnext\",-3,0.335",
            [new("a", "x\"y, z\r\nnext", -1.01m)]),
         new("header-only", "id,description,quantity,unit_price\r\n", [])])
    ];

    internal static Check Judge(string name, string? output, Row[] expected)
    {
        if (output is null) return new(name, false, "output-missing");
        try
        {
            using var document = JsonDocument.Parse(output);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() != expected.Length)
                return new(name, false, "row-count-or-array-mismatch");
            for (var i = 0; i < expected.Length; i++)
            {
                var actual = root[i];
                if (actual.ValueKind != JsonValueKind.Object || actual.EnumerateObject().Count() != 3 ||
                    !actual.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String ||
                    !actual.TryGetProperty("description", out var description) || description.ValueKind != JsonValueKind.String ||
                    !actual.TryGetProperty("total", out var total) || total.ValueKind != JsonValueKind.Number ||
                    !total.TryGetDecimal(out var amount) || id.GetString() != expected[i].Id ||
                    description.GetString() != expected[i].Description || amount != expected[i].Total)
                    return new(name, false, $"row-{i}-schema-or-value-mismatch");
            }
            return new(name, true, "exact-values");
        }
        catch (JsonException) { return new(name, false, "invalid-json"); }
    }
}
