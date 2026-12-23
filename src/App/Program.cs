using System.Runtime.InteropServices;
using Ombra.Native;

namespace Ombra.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Put back any brightness an earlier run left down, and stop: the uninstaller runs this before it
        // removes the program, so no display stays dimmed after Ombra is gone.
        if (args.Contains("--restore"))
        {
            Log.Init(Paths.LogFile);
            Engine.Restore.Run();
            Log.Flush();
            return 0;
        }
        // The setup wizard: OmbraSetup.exe runs it from a temporary copy of Ombra.
        if (args.Contains("--setup-wizard"))
        {
            // in the temp folder: uninstalling may remove the data folder
            Log.Init(Path.Combine(Path.GetTempPath(), "Ombra-setup-wizard.log"));
            return SetupWizard.Run(args);
        }
        // Checks Ombra can dim each display (a 1% nudge and a half-second overlay), for a bug report.
        int st = Array.IndexOf(args, "--selftest");
        if (st >= 0)
        {
            Win32.AttachConsole(-1);
            Log.Echo = true;
            Log.Init(Path.Combine(Path.GetTempPath(), "ombra-selftest.log"));
            int n = Engine.Restore.SelfTest(st + 1 < args.Length && int.TryParse(args[st + 1], out int which) ? which : -1);
            Log.Flush();
            return n;
        }
        // What Ombra finds on this PC, for a bug report (no settings are changed).
        if (args.Contains("--diagnose"))
        {
            Win32.AttachConsole(-1);
            Log.Echo = true;
            Log.Init(Path.Combine(Path.GetTempPath(), "ombra-diagnose.log"));
            Engine.Restore.Diagnose();
            Log.Flush();
            return 0;
        }

        Log.Echo = args.Contains("--console");
        Log.Init(Paths.LogFile);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { Log.Crash("unhandled", e.ExceptionObject as Exception); Log.Flush(); };
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.E("task", "unobserved task fault", e.Exception); e.SetObserved(); };

        // One Ombra per user session. A second launch opens the first one's window.
        nint mutex = Win32.CreateMutexW(0, true, "Local\\Ombra-" + Environment.UserName + App.Instance);
        bool exists = Marshal.GetLastPInvokeError() == 183 /*ERROR_ALREADY_EXISTS*/;
        if (exists && args.Contains("--updated"))
        {
            // the copy being replaced is on its way out: wait for it, then carry on
            uint w = Win32.WaitForSingleObject(mutex, 15000);
            exists = !(w == 0 || w == 0x80 /*WAIT_ABANDONED*/);
        }
        if (exists)
        {
            // the handle keeps the name alive even though this copy never owned it: close it before leaving,
            // or the next launch after the real one quits would be refused too
            Win32.CloseHandle(mutex);
            if (!args.Contains(Shared.Autostart.Arg))
            {
                nint other = Win32.FindWindowW(App.MainClass, null);
                if (other != 0)
                {
                    // this copy was just opened, so Windows lets it hand on the right to come to the front: without
                    // it, the window could open behind the others with only its taskbar button flashing
                    Win32.GetWindowThreadProcessId(other, out uint pid);
                    Win32.AllowSetForegroundWindow((int)pid);
                    Win32.PostMessageW(other, App.WM_SHOW_EXISTING, 0, 0);
                }
            }
            Log.I("app", "already running");
            Log.Flush();
            return 0;
        }

        Log.ScrubOld(Paths.Home);
        int code;
        try { code = new App(args).Run(); }
        catch (Exception ex) { Log.Crash("fatal", ex); code = 1; }
        Log.I("app", $"exit {code}");
        Log.Flush();
        GC.KeepAlive(mutex);
        return code;
    }
}
