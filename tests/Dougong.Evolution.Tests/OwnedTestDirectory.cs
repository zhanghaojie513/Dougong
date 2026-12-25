namespace Dougong.Evolution.Tests;

internal static class OwnedTestDirectory
{
    internal static void Delete(string path)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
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
                Thread.Sleep(20);
            }
        }
    }
}
