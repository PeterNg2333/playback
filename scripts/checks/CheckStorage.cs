static class CheckStorage
{
    // The checks run from scripts/checks/bin/<configuration>/<framework>/.
    public static string DataPath { get; } = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../app/data"));

    public static string BackupFolder => Path.Combine(DataPath, "backups");
}
