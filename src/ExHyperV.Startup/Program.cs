using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;

[assembly: AssemblyTitle("ExHyperV Startup")]
[assembly: AssemblyProduct("ExHyperV")]

namespace ExHyperV.Startup;

// A normal user application. Windows handles consent according to ExHyperV's manifest.
internal static class Program
{
    private const string Suffix = ".Startup.exe";

    [STAThread]
    private static int Main(string[] args)
    {
        string launcher = Assembly.GetExecutingAssembly().Location;
        if (args.Length != 1 || args[0] != "--login" ||
            !launcher.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase)) return 87;
        string app = launcher.Substring(0, launcher.Length - Suffix.Length) + ".exe";
        if (!File.Exists(app)) return 2;
        try
        {
            using (Process.Start(new ProcessStartInfo(app, "--login")
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(app)
            })) { }
            return 0;
        }
        catch (Win32Exception error)
        {
            // Declining the Windows consent dialog ends this login attempt.
            return error.NativeErrorCode;
        }
    }
}
