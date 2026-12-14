using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private const string SurfaceProfile = "tools-public-surface-v6";

    // A host-supplied public contract only. Shape screening cannot establish behavior.
    private static string[] MissingSurface(string source, IReadOnlyDictionary<string,string[]> requirements, CancellationToken ct)
    {
        if (requirements.Count == 0) return [];
        var tree = CSharpSyntaxTree.ParseText(source, cancellationToken:ct);
        var compilation = CSharpCompilation.Create("PublicSurface", [tree],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var missing = new List<string>();
        foreach (var (name, members) in requirements)
        {
            ct.ThrowIfCancellationRequested();
            var symbol = compilation.GetTypeByMetadataName(name);
            if (symbol is not { DeclaredAccessibility: Accessibility.Public, ContainingType: null })
            {
                missing.Add("public top-level type " + name);
                continue;
            }
            foreach (var member in members)
                if (!symbol.GetMembers(member).Any(m=>m.DeclaredAccessibility==Accessibility.Public))
                    missing.Add(name + "." + member);
        }
        return missing.ToArray();
    }

    private static async Task CheckSurfaceReplayAsync(string root, CancellationToken ct)
    {
        var dir=Path.Combine(root,"artifacts","auto-harness-boundary","batch-6","trials");
        var contract=new Dictionary<string,string[]> {
            ["Dougong.Cli.Terminal.Theme"]=["CurrentName","Current","Effective","Mono","Zhugou","OverrideForTesting"],
            ["Dougong.Cli.Terminal.PaletteSet"]=["Accent","Muted"] };
        foreach (var id in new[]{"5bfadb96433346fca08bda34beed030a","bd26235141e54c0f87c8432ab07fe2ee"})
        {
            var source=await File.ReadAllTextAsync(Path.Combine(dir,id,"handoff","source.cs"),ct);
            if(!MissingSurface(source,contract,ct).Contains("public top-level type Dougong.Cli.Terminal.Theme"))
                throw new InvalidDataException("Missing top-level type was not detected");
        }
        var fixedSource=await GitAsync(root,["show","2ae6629:src/Dougong.Cli/Terminal/Palette.cs"],ct);
        if(MissingSurface(fixedSource,contract,ct).Length!=0) throw new InvalidDataException("Historical fix rejected");
        Console.WriteLine("Public surface: both incorrect submissions rejected, historical fix accepted.");
    }
}
