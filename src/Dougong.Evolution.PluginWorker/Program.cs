using System.Reflection;
using System.Runtime.Loader;

// Zero-dependency out-of-process bootstrapper for agent-plugin.v1 worker isolation.
// Resolves Dougong.Evolution.dll and its sibling assemblies dynamically so this launcher
// has no compile-time cycle with Dougong.Evolution and ships cleanly inside Dougong.Evolution.nupkg.
string? evolutionDll = null;
for (var i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--evolution-dll")
    {
        evolutionDll = args[i + 1];
        break;
    }
}

if (string.IsNullOrWhiteSpace(evolutionDll) || !File.Exists(evolutionDll))
{
    Console.Error.WriteLine("Missing or invalid --evolution-dll path.");
    return 2;
}

var fullPath = Path.GetFullPath(evolutionDll);
var baseDir = Path.GetDirectoryName(fullPath)!;
var resolver = new AssemblyDependencyResolver(fullPath);

AssemblyLoadContext.Default.Resolving += (_, name) =>
{
    var resolved = resolver.ResolveAssemblyToPath(name);
    if (resolved is not null && File.Exists(resolved))
        return AssemblyLoadContext.Default.LoadFromAssemblyPath(resolved);

    var sibling = Path.Combine(baseDir, name.Name + ".dll");
    return File.Exists(sibling) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(sibling) : null;
};

var asm = AssemblyLoadContext.Default.LoadFromAssemblyPath(fullPath);
var hostType = asm.GetType("Dougong.Evolution.HarnessPluginWorkerHost")
    ?? throw new InvalidOperationException("HarnessPluginWorkerHost not found in Dougong.Evolution.");
var runMethod = hostType.GetMethod("RunStdioAsync", BindingFlags.Public | BindingFlags.Static)
    ?? throw new InvalidOperationException("HarnessPluginWorkerHost.RunStdioAsync not found.");

var task = (Task<int>)runMethod.Invoke(null, [CancellationToken.None])!;
return await task.ConfigureAwait(false);
