using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dougong.Evolution;

/// <summary>Tool-free projection of header + tab-separated key/label lines into ordered groups.
/// Only prefixes of supplied input keys may be emitted. No external data or arbitrary code.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HarnessGrouping(int KeyLength, IReadOnlyDictionary<string, string> Categories, string DefaultGroup)
{
    internal void Validate()
    {
        static bool Word(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 48 &&
            value.All(c => char.IsLetter(c) || c is '_' or '-');
        if (KeyLength is < 1 or > 128 || Categories is not { Count: > 0 and <= 32 } ||
            !Word(DefaultGroup) || Categories.Any(k => !Word(k.Key) || !Word(k.Value)))
            throw new InvalidDataException("Invalid grouping rules.");
    }

    public string? Project(string input)
    {
        Validate();
        if (input.Length > 16384) return null;
        var rows = input.ReplaceLineEndings("\n").Split('\n');
        if (rows.Length < 2 || rows[0].Contains('\t')) return null;
        var groups = Categories.Values.Append(DefaultGroup).Distinct().ToDictionary(v => v, _ => new List<string>());
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows.Skip(1))
        {
            var index = row.IndexOf('\t');
            if (index < KeyLength || index == row.Length - 1 || !row[..index].All(char.IsAsciiLetterOrDigit)) return null;
            var key = row[..KeyLength];
            if (!keys.Add(key)) return null;
            var label = row[(index + 1)..].Split(['(', ':', ' ', '\t'], 2)[0];
            groups[Categories.GetValueOrDefault(label, DefaultGroup)].Add(key);
        }
        return JsonSerializer.Serialize(groups);
    }
}
