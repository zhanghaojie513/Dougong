namespace Dougong.Evolution;

// For disposable directories created by the SDK. Git object files are read-only on Windows.
internal static class OwnedDirectory
{
    internal static void Delete(string path)
    {
        if (!Directory.Exists(path)) return;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(path, "*", options))
        {
            var attributes = File.GetAttributes(file);
            if ((attributes & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
        }
        Directory.Delete(path, true);
    }
}
