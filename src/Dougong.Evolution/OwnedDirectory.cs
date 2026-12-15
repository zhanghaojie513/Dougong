using System.Diagnostics;

namespace Dougong.Evolution;

// For disposable directories created by the SDK. Git object files are read-only on Windows.
internal static class OwnedDirectory
{
    internal static void Delete(string path)
    {
        var clock = Stopwatch.StartNew();
        while (Directory.Exists(path))
        {
            try
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
                foreach (var file in Directory.EnumerateFiles(path, "*", options))
                {
                    var attributes = File.GetAttributes(file);
                    if ((attributes & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                }
                Directory.Delete(path, true);
                return;
            }
            catch (Exception ex) when (OperatingSystem.IsWindows() &&
                ex is IOException or UnauthorizedAccessException && (ex.HResult & 0xffff) is 5 or 32 or 33 &&
                clock.Elapsed < TimeSpan.FromSeconds(2))
            {
                // Recently exited dotnet processes and scanners may briefly retain a handle.
                Thread.Sleep(20);
            }
        }
    }
}
