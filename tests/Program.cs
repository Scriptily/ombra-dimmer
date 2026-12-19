using System.Diagnostics;
using System.Reflection;

namespace Ombra.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class ScenarioAttribute(string name) : Attribute { public string Name { get; } = name; }

/// <summary>
/// Runs every [Scenario] against Ombra's real code and the fakes. The exit code is the number of failures.
/// Pass a word to run only the scenarios whose method name contains it, --part 2/4 to run the second quarter of
/// them (the parts can run side by side, see run.sh), or --example-config PATH to write
/// ombra.config.example.json from the real defaults.
/// </summary>
public static class Program
{
    public static string LogPath { get; private set; }

    public static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--example-config")
        {
            File.WriteAllText(args[1], System.Text.Json.JsonSerializer.Serialize(new App.Config(), App.ConfigJson.Default.Config) + Environment.NewLine);
            Console.WriteLine("wrote " + args[1]);
            return 0;
        }
        int part = 0, parts = 1;
        if (args.Length == 2 && args[0] == "--part")
        {
            var p = args[1].Split('/'); part = int.Parse(p[0]) - 1; parts = int.Parse(p[1]); args = [];
        }
        string filter = args.Length > 0 ? args[0] : null;
        var all = typeof(Scenarios).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Select(m => (m, a: m.GetCustomAttribute<ScenarioAttribute>()))
            .Where(x => x.a != null && (filter == null || x.m.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            .Where((x, i) => i % parts == part)
            .ToList();
        string log = LogPath = Path.Combine(AppContext.BaseDirectory, parts > 1 ? $"scenarios-{part + 1}.log" : "scenarios.log");
        try { File.Delete(log); } catch { }
        App.Log.Init(log);
        int failed = 0;
        var sw = Stopwatch.StartNew();
        foreach (var (m, a) in all)
        {
            double began = sw.Elapsed.TotalSeconds;
            try { m.Invoke(null, null); double took = sw.Elapsed.TotalSeconds - began; Console.WriteLine($"  pass  {(took > 1 ? $"({took:0.0} s, {m.Name}) " : "")}{a.Name}"); }
            catch (TargetInvocationException e)
            {
                failed++;
                var inner = e.InnerException!;
                Console.WriteLine($"  FAIL  {a.Name}\n        {m.Name}: {inner.Message}");
                if (inner.GetType() != typeof(Exception)) Console.WriteLine("        " + (inner.StackTrace ?? "").Split('\n').FirstOrDefault()?.Trim());
            }
        }
        App.Log.Flush();
        if (failed > 0) Console.WriteLine("        log: " + log);
        Console.WriteLine($"\n{all.Count - failed}/{all.Count} passed in {sw.Elapsed.TotalSeconds:0.0}s");
        return failed;
    }
}
