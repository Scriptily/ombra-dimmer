using System.Diagnostics;
using System.Net.Http;

namespace Ombra.App;

/// <summary>What the setup wizard checks and runs (Isola's, the parts Ombra needs).</summary>
public static class SetupChecks
{
    /// <summary>Windows 10 version 2004 or later.</summary>
    public static bool WindowsSupported(Version v) => v.Major > 10 || (v.Major == 10 && v.Build >= 19041);

    public static (int code, string output) Run(string file, string args, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi);
            if (p == null) return (-1, "couldn't start " + file);
            var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } return (-2, file + " took too long"); }
            return (p.ExitCode, (o.Result + "\n" + e.Result).Trim());
        }
        catch (Exception ex) { return (-1, ex.Message); }
    }

    public static Version InstalledVersion(string exe)
    {
        try
        {
            if (!File.Exists(exe)) return null;
            var s = FileVersionInfo.GetVersionInfo(exe).ProductVersion?.Split('+')[0];
            return Version.TryParse(s, out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;
        }
        catch { return null; }
    }

    /// <summary>A newer setup from GitHub, kept only if it matches the hash its release published.</summary>
    public static (string file, string error) DownloadVerified(string url, string sha, Version v)
    {
        try
        {
            if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(sha)) return (null, "the release has no verifiable setup");
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Ombra-Setup/1.0");
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Accept.ParseAdd("application/octet-stream");
            using var r = http.Send(req);
            r.EnsureSuccessStatusCode();
            string file = Path.Combine(Path.GetTempPath(), $"OmbraSetup-{v.Major}.{v.Minor}.{v.Build}.exe");
            using (var fs = File.Create(file)) r.Content.ReadAsStream().CopyTo(fs);
            string got = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();
            if (!string.Equals(got, sha, StringComparison.OrdinalIgnoreCase)) { try { File.Delete(file); } catch { } return (null, "it didn't match its published hash"); }
            return (file, null);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }
}
