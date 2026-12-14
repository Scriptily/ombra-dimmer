namespace Ombra.App;

/// <summary>
/// Everything Ombra writes lives in one folder: %LOCALAPPDATA%\Ombra when installed, apart from the
/// program files an update replaces. Run from the project during development, it's the project folder
/// (beside the config example); a portable copy (portable.txt beside the exe) keeps it beside itself.
/// OMBRA_HOME overrides all of these.
/// </summary>
public static class Paths
{
    static string home;

    public static string Home
    {
        get
        {
            if (home != null) return home;
            string env = Environment.GetEnvironmentVariable("OMBRA_HOME");
            if (!string.IsNullOrWhiteSpace(env)) return home = Directory.CreateDirectory(env).FullName;
            string exeDir = AppContext.BaseDirectory.TrimEnd('\\');
            for (var d = new DirectoryInfo(exeDir); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "Ombra.csproj"))) return home = d.FullName;
            if (File.Exists(Path.Combine(exeDir, "portable.txt"))) return home = exeDir;
            return home = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ombra")).FullName;
        }
        set => home = value;
    }

    public static string Config => Path.Combine(Home, "ombra.config.json");
    public static string LogFile => Path.Combine(Home, "ombra.log");
    /// <summary>The brightness each display had before Ombra dimmed it, kept until it's put back (see Journal).</summary>
    public static string Journal => Path.Combine(Home, "restore.json");
    /// <summary>The version that last ran here, to tell after an update that one happened (however it was installed).</summary>
    public static string LastRun => Path.Combine(Home, "last-run-version.txt");
}
