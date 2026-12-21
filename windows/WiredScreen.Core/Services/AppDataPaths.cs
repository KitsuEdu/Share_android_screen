namespace WiredScreen.Core.Services;

public static class AppDataPaths
{
    public const string DirectoryName = "WiredScreen-Experimental";

    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DirectoryName);
}
