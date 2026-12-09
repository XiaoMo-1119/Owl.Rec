namespace OwlRec.Core.Storage;

internal static class InstallationLayout
{
    internal const string ProgramDirectoryName = "app";
    internal const string LayoutMarkerFileName = "owlrec-install-layout.v1";
    internal const string InventoryFileName = "owlrec-managed-dlls.txt";

    internal static string InstallRoot => ResolveInstallRoot(AppContext.BaseDirectory);
    internal static bool IsOrganized => !string.Equals(InstallRoot,
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory)),
        StringComparison.OrdinalIgnoreCase);

    internal static string ResolveInstallRoot(string programDirectory)
    {
        var program = new DirectoryInfo(Path.GetFullPath(programDirectory));
        return IsProgramSubfolder(program) ? program.Parent!.FullName : program.FullName;
    }

    internal static bool IsProgramSubfolder(string path) => IsProgramSubfolder(new DirectoryInfo(path));

    private static bool IsProgramSubfolder(DirectoryInfo directory) =>
        directory.Parent is not null &&
        directory.Name.Equals(ProgramDirectoryName, StringComparison.OrdinalIgnoreCase) &&
        File.Exists(Path.Combine(directory.FullName, LayoutMarkerFileName));

    internal static bool IsProtectedProgramDirectory(string path, string programDirectory)
    {
        var program = Path.TrimEndingDirectorySeparator(Path.GetFullPath(programDirectory));
        var install = ResolveInstallRoot(program);
        return path.Equals(install, StringComparison.OrdinalIgnoreCase) ||
               path.Equals(program, StringComparison.OrdinalIgnoreCase) ||
               (!program.Equals(install, StringComparison.OrdinalIgnoreCase) &&
                path.StartsWith(program + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    internal static string ResolveDarktidePatternsPath(string programDirectory)
    {
        var relative = Path.Combine("Config", "darktide_patterns.json");
        var root = ResolveInstallRoot(programDirectory);
        var legacyOverride = Path.Combine(root, relative);
        // Setup removes only a byte-for-byte known default from the old root.
        // Anything left there might be the user's customized detector patterns.
        return File.Exists(legacyOverride) ? legacyOverride : Path.Combine(programDirectory, relative);
    }
}
