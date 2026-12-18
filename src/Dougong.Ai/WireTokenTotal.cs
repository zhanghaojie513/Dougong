namespace Dougong.Ai;

internal static class WireTokenTotal
{
    // OpenAI input already includes cached tokens. Anthropic reports cache reads
    // and creations separately. Never infer missing input or final output.
    internal static long? Resolve(long? reported, long? input, long? output, long? read = null, long? creation = null)
    {
        if (reported.HasValue) return reported >= 0 ? reported : null;
        if (input is not >= 0 || output is not >= 0 || read < 0 || creation < 0) return null;
        decimal sum = (decimal)input.Value + output.Value + (read ?? 0) + (creation ?? 0);
        return sum <= long.MaxValue ? (long)sum : null;
    }
}
