using System.Text.Json;
using System.Text.Encodings.Web;

namespace Dougong.Evolution;

/// <summary>Bound a complete submission independently of provider token accounting.</summary>
internal sealed record RepositoryOutputBudget(int Edits,int Text,int PayloadBytes,int OutputTokens)
{
    private static readonly JsonSerializerOptions Wire=new(){Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping};

    internal static RepositoryOutputBudget For(int lines,int characters)
    {
        if(lines<1 || characters<0)throw new InvalidDataException("Missing source budget.");
        var edits=Math.Min(lines,32);
        var payload=(int)Math.Clamp((long)characters+edits*96,4096,10240);
        // Allow a token per UTF-8 byte plus envelope and formatting headroom.
        return new(edits,Math.Min(payload/2,4096),payload,Math.Max(8192,payload+2048));
    }

    internal void ValidateWire(JsonElement submission)
    {
        if(JsonSerializer.SerializeToUtf8Bytes(submission,Wire).Length>PayloadBytes)
            throw new InvalidDataException("Submission exceeds the source edit budget.");
    }

    internal void Validate(JsonElement submission)
    {
        ValidateWire(submission);
        var edits=submission.GetProperty("edits");
        if(edits.GetArrayLength()<1 || edits.GetArrayLength()>Edits ||
           edits.EnumerateArray().Any(e=>e.GetProperty("text").GetString()?.Length>Text))
            throw new InvalidDataException("Submission exceeds the source edit budget.");
    }
}
