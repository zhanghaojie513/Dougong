using System.Text.Json;

namespace Dougong.Evolution;

internal static class RepositoryStrategyOperation
{
    internal const string OpName = "apply_strategy";

    internal static RepositoryRange[]? TryCompile(JsonElement submission, RepositorySuggestion? suggestion)
    {
        if (submission.ValueKind != JsonValueKind.Object)
            return null;

        bool hasStrategy = false;
        bool topLevelValid = true;
        int editsCount = 0;
        JsonElement edits = default;
        var topSeen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var property in submission.EnumerateObject())
        {
            if (!topSeen.Add(property.Name) || !string.Equals(property.Name, "edits", StringComparison.Ordinal))
                topLevelValid = false;

            if (!string.Equals(property.Name, "edits", StringComparison.Ordinal))
                continue;

            editsCount++;
            edits = property.Value;
            if (property.Value.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var item in property.Value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;

                foreach (var field in item.EnumerateObject())
                {
                    if (string.Equals(field.Name, "op", StringComparison.Ordinal) &&
                        field.Value.ValueKind == JsonValueKind.String &&
                        string.Equals(field.Value.GetString(), OpName, StringComparison.Ordinal))
                    {
                        hasStrategy = true;
                    }
                }
            }
        }

        if (!hasStrategy)
            return null;

        if (!topLevelValid || editsCount != 1 || edits.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Invalid apply_strategy submission.");

        if (edits.GetArrayLength() != 1)
            throw new InvalidDataException("apply_strategy cannot be mixed with other edits.");

        var edit = edits[0];
        if (edit.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Invalid apply_strategy edit.");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        JsonElement op = default;
        JsonElement target = default;
        JsonElement lines = default;

        foreach (var field in edit.EnumerateObject())
        {
            if (!seen.Add(field.Name))
                throw new InvalidDataException($"Duplicate apply_strategy property '{field.Name}'.");

            switch (field.Name)
            {
                case "op":
                    op = field.Value;
                    break;
                case "target":
                    target = field.Value;
                    break;
                case "lines":
                    lines = field.Value;
                    break;
                default:
                    throw new InvalidDataException($"Unexpected apply_strategy property '{field.Name}'.");
            }
        }

        if (seen.Count != 3 ||
            op.ValueKind != JsonValueKind.String ||
            !string.Equals(op.GetString(), OpName, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Invalid apply_strategy edit fields.");
        }

        if (suggestion is null || string.IsNullOrEmpty(suggestion.Target))
            throw new InvalidDataException("No host strategy suggestion is available.");

        if (target.ValueKind != JsonValueKind.String ||
            !string.Equals(target.GetString(), suggestion.Target, StringComparison.Ordinal))
        {
            throw new InvalidDataException("apply_strategy target does not match host suggestion.");
        }

        if (lines.ValueKind != JsonValueKind.Array || lines.GetArrayLength() != 0)
            throw new InvalidDataException("apply_strategy requires an empty lines array.");

        return [suggestion.Expected];
    }
}
