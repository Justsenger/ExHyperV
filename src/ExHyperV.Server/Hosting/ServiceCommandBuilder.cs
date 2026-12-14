using System.Diagnostics;
using System.Text.RegularExpressions;
using ExHyperV.Server.Localization;

namespace ExHyperV.Server.Hosting;

internal static class ServiceCommandBuilder
{
    internal static string ValidateName(string name) =>
        Regex.IsMatch(name, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,79}\z", RegexOptions.CultureInvariant)
            ? name : throw new ArgumentException(L.Get("Service_InvalidName"));

    internal static ProcessStartInfo Build(LaunchOptions options, string executable, string[] args)
    {
        string name = ValidateName(options.ServiceName);
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"))
            { UseShellExecute = false, CreateNoWindow = true };
        if (options.Command == Command.Uninstall)
        {
            info.ArgumentList.Add("delete");
            info.ArgumentList.Add(name);
            return info;
        }
        if (options.Command != Command.Install) throw new ArgumentException(L.Get("Service_CommandRequired"));
        var command = new List<string> { Path.GetFullPath(executable) };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
#pragma warning disable IL3000
            string location = typeof(Program).Assembly.Location;
#pragma warning restore IL3000
            if (!string.IsNullOrEmpty(location))
                command.Add(location);
        }
        command.AddRange(["--service", "--service-name", name, "--state-dir", options.StateDirectory]);
        for (int index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--read-only": case "--read-write": command.Add(args[index]); break;
                case "--url": case "--toolsets": case "--cors-origins": case "--lang":
                    command.Add(args[index]); command.Add(args[++index]); break;
                case var langArg when langArg.StartsWith("--lang=", StringComparison.Ordinal):
                    command.Add("--lang"); command.Add(langArg["--lang=".Length..]); break;
                case "--state-dir": case "--service-name": index++; break;
            }
        }
        foreach (string arg in new[] { "create", name, "binPath=", string.Join(" ", command.Select(Quote)), "start=", "auto" })
            info.ArgumentList.Add(arg);
        return info;
    }

    private static string Quote(string value)
    {
        if (value.Contains('"') || value.Any(char.IsControl)) throw new ArgumentException(L.Get("Service_InvalidArgChars"));
        // Windows doubles trailing backslashes inside a quoted argument.
        return "\"" + value + new string('\\', value.Length - value.TrimEnd('\\').Length) + "\"";
    }

    internal static void ValidateInstall(LaunchOptions options, string? rootToken = null)
        => ValidateInstallCore(
            options,
            machineToken: rootToken ?? Environment.GetEnvironmentVariable("EXHYPERV_SERVER_TOKEN", EnvironmentVariableTarget.Machine),
            processToken: Environment.GetEnvironmentVariable("EXHYPERV_SERVER_TOKEN", EnvironmentVariableTarget.Process));

    internal static void ValidateInstallCore(LaunchOptions options, string? machineToken, string? processToken)
    {
        if (options.Command != Command.Install) throw new ArgumentException(L.Get("Service_CommandRequired"));
        _ = ValidateName(options.ServiceName);
        var store = new PasswordStore(options.StateDirectory);
        store.EnsureDirectory();
        bool hasPassword = store.Load() != null;
        if (!string.IsNullOrEmpty(machineToken) && !Authentication.ValidToken(machineToken))
            throw new ArgumentException(L.Get("Auth_InvalidTokenFormat"));
        if (!hasPassword && string.IsNullOrEmpty(machineToken))
        {
            if (!string.IsNullOrEmpty(processToken))
                throw new ArgumentException(L.Get("Auth_ServiceProcessTokenNotVisible"));
            throw new ArgumentException(L.Get("Auth_ServiceRequiresCredential"));
        }
    }

    internal static async Task<int> Execute(LaunchOptions options, string[] args)
    {
        if (options.Command == Command.Install)
            ValidateInstall(options);
        using var process = Process.Start(Build(options, Environment.ProcessPath!, args))!;
        await process.WaitForExitAsync();
        return process.ExitCode;
    }
}
