namespace Finance.Tests;

/// <summary>The checkout the tests run in, for the tests that read the source and the fixtures.</summary>
internal static class Repository
{
    public static string Root { get; } = Find();

    private static string Find()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Finance.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Finance.slnx not found above the test binaries.");
    }
}
