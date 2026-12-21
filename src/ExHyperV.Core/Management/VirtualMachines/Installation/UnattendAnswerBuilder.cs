using System.Globalization;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;

namespace ExHyperV.Services;

internal static class UnattendAnswerBuilder
{
    private static readonly XNamespace Ns = "urn:schemas-microsoft-com:unattend";
    private static readonly XNamespace Wcm = "http://schemas.microsoft.com/WMIConfig/2002/State";

    internal static string? ClientSetupKey(string editionId) => editionId.ToUpperInvariant() switch
    {
        // Retail defaults from sources/product.ini [cmi]. Setup validates the key even with /IMAGE/INDEX.
        "PROFESSIONAL" => "VK7JG-NPHTM-C97JM-9MPGT-3V66T",
        "CORE" => "YTMG3-N6DKC-DKB77-7M9GH-8HVX7",
        "COREN" => "4CPRK-NM3K3-X6XXQ-RXX86-WXCHW",
        "CORESINGLELANGUAGE" => "BT79Q-G7N6G-PGBYW-4YWX6-6F4BT",
        "CORECOUNTRYSPECIFIC" => "N2434-X9D7W-8PF6X-8DV9T-8TYMD",
        "ENTERPRISE" => "NPPR9-FWDCX-D2C8J-H872K-2YT43",
        "EDUCATION" => "NW6C2-QMPVW-D7KKK-3GKT6-VCFB2",
        "ENTERPRISEN" => "DPH2V-TTNVB-4X9Q3-TJR4H-KHJW4",
        "EDUCATIONN" => "2WH4N-8QGBV-H22JP-CT43Q-MDWWJ",
        "PROFESSIONALWORKSTATION" => "NRG8B-VKK3Q-CXVCJ-9G2XF-6Q84J",
        "PROFESSIONALEDUCATION" => "6TP4R-GNPTD-KYYHQ-7B7DP-J447Y",
        "PROFESSIONALN" => "MH37W-N47XK-V7XM9-C7227-GCQG9",
        _ => null
    };

    internal static string? SetupKey(WindowsInstallEdition e)
    {
        if (!string.IsNullOrWhiteSpace(e.MediaSetupKey)) return e.MediaSetupKey;
        if (e.Version.Major == 10 && e.InstallationType.Equals("Client", StringComparison.OrdinalIgnoreCase))
            return ClientSetupKey(e.EditionId);
        if (e.Version.Major == 10 && (e.IsServerCore || e.InstallationType.Equals("Server", StringComparison.OrdinalIgnoreCase)))
            return (e.Version.Build, e.EditionId.ToUpperInvariant()) switch
            {
                (20348, "SERVERSTANDARD") => "VDYBN-27WPP-V4HQT-9VMD4-VMK7H",
                (17763, "SERVERSTANDARD") => "N69G4-B89J2-4G8F4-WWYCC-J464C",
                (17763, "SERVERDATACENTER") => "WMDGN-G9PQG-XVVXX-R3X43-63DFG",
                (26100, "SERVERSTANDARD") => "TVRH6-WHNXV-R9WG3-9XRFY-MY832",
                (26100, "SERVERDATACENTER") => "D764K-2NDRG-47T6Q-P8T8W-YP6DF",
                (20348, "SERVERDATACENTER") => "WX4NM-KYWYW-QJJR4-XV3QB-6VM33",
                _ => null
            };
        return null;
    }

    internal static string ComputerName(string name, Guid vmId)
    {
        var ascii = new string(name.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        ascii = ascii[..Math.Min(15, ascii.Length)].TrimEnd('-');
        return ascii.Length == 0 || ascii.All(char.IsAsciiDigit) ? $"VM-{vmId:N}"[..15] : ascii;
    }

    internal static void ValidateAccount(string user, string computer)
    {
        if (!IsValidAccount(user, computer)) throw new ArgumentException("Invalid local administrator name.");
    }

    internal static bool IsValidAccount(string user, string computer)
    {
        string[] reserved = ["Administrator", "Guest", "DefaultAccount", "WDAGUtilityAccount", "DefaultUser0", "NONE",
            "SYSTEM", "LOCAL SERVICE", "NETWORK SERVICE", "Administrators", "Users", "Guests", "CON", "PRN", "AUX", "NUL"];
        return !(string.IsNullOrWhiteSpace(user) || user.Length > 20 || user != user.Trim() || user.EndsWith('.')
            || user.All(c => c == '.') || user.Any(c => char.IsControl(c) || "\"/\\[]:;|=,+*?<>@%".Contains(c))
            || user.Equals(computer, StringComparison.OrdinalIgnoreCase)
            || reserved.Contains(user, StringComparer.OrdinalIgnoreCase)
            || (user.Length == 4 && char.IsAsciiDigit(user[3]) && user[..3].ToUpperInvariant() is "COM" or "LPT"));
    }

    internal static XDocument Build(Guid vmId, Guid runToken, WindowsInstallEdition edition, int generation,
        string name, string user, string? password, string language, bool autoLogon, bool labConfig, bool bypassNro)
    {
        string computer = ComputerName(name, vmId);
        if (!WindowsUnattendedInstallService.IsValidAdministratorName(vmId, name, user))
            throw new ArgumentException("Invalid local administrator name.");
        string? setupKey = SetupKey(edition);
        if (edition.RequiresKeyWarning || !edition.IsCompatible || edition.Index <= 0 || generation is not (1 or 2) || runToken == Guid.Empty
            || !edition.Languages.Contains(language, StringComparer.OrdinalIgnoreCase)
            || edition.RequiresPassword && string.IsNullOrEmpty(password)) throw new ArgumentException("Invalid unattended installation settings.");
        password ??= string.Empty;
        try { XmlConvert.VerifyXmlChars(password); XmlConvert.VerifyXmlChars(user); }
        catch (XmlException) { throw new ArgumentException("Invalid account characters."); }
        language = CultureInfo.GetCultureInfo(language).Name;

        static XElement E(string name, params object?[] content) => new(Ns + name, content);
        static XElement Add(string name, params object?[] content) => E(name, new XAttribute(Wcm + "action", "add"), content);
        XElement Component(string id, params object?[] content) => E("component",
            new XAttribute("name", "Microsoft-Windows-" + id), new XAttribute("processorArchitecture", edition.Architecture),
            new XAttribute("publicKeyToken", "31bf3856ad364e35"), new XAttribute("language", "neutral"),
            new XAttribute("versionScope", "nonSxS"), content);
        static XElement Pass(string pass, params object?[] content) => E("settings", new XAttribute("pass", pass), content);
        XElement Locale(string component, bool pe = false) => Component(component,
            pe ? E("SetupUILanguage", E("UILanguage", language)) : null,
            E("InputLocale", language), E("SystemLocale", language), E("UILanguage", language), E("UserLocale", language));
        static XElement Partition(int order, string type, int? size = null) => Add("CreatePartition",
            E("Order", order), E("Type", type), size.HasValue ? E("Size", size) : E("Extend", true));
        static XElement Format(int order, int id, string fs, bool active = false) => Add("ModifyPartition",
            E("Order", order), E("PartitionID", id), E("Format", fs), active ? E("Active", true) : null);
        static XElement Command(int order, string path) => Add("RunSynchronousCommand", E("Order", order), E("Path", path));
        XElement Password() => E("Password", E("Value", password.Length == 0 ? null : password), E("PlainText", true));
        bool gpt = generation == 2;
        int os = gpt ? 3 : 2;
        var disk = Add("Disk", E("DiskID", 0), E("WillWipeDisk", true),
            E("CreatePartitions", Partition(1, gpt ? "EFI" : "Primary", gpt ? 260 : 500),
                gpt ? Partition(2, "MSR", 16) : null, Partition(os, "Primary")),
            E("ModifyPartitions", Format(1, 1, gpt ? "FAT32" : "NTFS", !gpt), Format(2, os, "NTFS")));
        string[] bypass = ["TPM", "SecureBoot", "RAM", "CPU", "Storage"];
        // Older Windows logon processing skips RunOnce commands at MAX_PATH.
        // reg.exe defaults to REG_SZ, and a GUID needs no quoting.
        string firstLogon = "cmd.exe /d /c reg.exe add \"HKLM\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Winlogon\" /v AutoLogonCount /t REG_DWORD /d 0 /f"
            + " && reg.exe add \"HKLM\\SOFTWARE\\Microsoft\\Virtual Machine\\Guest\" /v ExHyperV.UnattendDone /d " + runToken.ToString("D") + " /f";
        var setup = edition.UseImageIndexDeployment
            ? Component("Setup", E("UserData", E("AcceptEula", true)),
                E("RunSynchronous", Command(1, ImageIndexCommand(runToken, edition))))
            : Component("Setup",
                E("DiskConfiguration", disk, E("WillShowUI", "OnError")),
                E("ImageInstall", E("OSImage", E("InstallFrom", Add("MetaData", E("Key", "/IMAGE/INDEX"), E("Value", edition.Index))),
                    E("InstallTo", E("DiskID", 0), E("PartitionID", os)), E("WillShowUI", "OnError"))),
                E("UserData", E("AcceptEula", true), E("ProductKey", E("Key", setupKey), E("WillShowUI", "OnError"))),
                labConfig ? E("RunSynchronous", bypass.Select((b, i) => Command(i + 1,
                    $@"cmd.exe /c reg.exe add HKLM\SYSTEM\Setup\LabConfig /v Bypass{b}Check /t REG_DWORD /d 1 /f"))) : null);
        // Server OOBE separately prompts for the built-in Administrator password.
        // Give it a per-install secret independent of the user's named administrator.
        XElement? builtinPassword = edition.RequiresPassword ? E("AdministratorPassword",
            E("Value", Convert.ToHexString(RandomNumberGenerator.GetBytes(24)) + "a7!"), E("PlainText", true)) : null;
        return new XDocument(E("unattend", new XAttribute(XNamespace.Xmlns + "wcm", Wcm),
            Pass("windowsPE", Locale("International-Core-WinPE", true), setup),
            Pass("specialize", Component("Shell-Setup", E("ComputerName", computer),
                edition.UseImageIndexDeployment && !string.IsNullOrWhiteSpace(edition.MediaSetupKey)
                    ? E("ProductKey", edition.MediaSetupKey) : null), Locale("International-Core"),
                bypassNro ? Component("Deployment", E("RunSynchronous", Command(1,
                    @"cmd.exe /c reg.exe add HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\OOBE /v BypassNRO /t REG_DWORD /d 1 /f"))) : null),
            Pass("oobeSystem", Locale("International-Core"), Component("Shell-Setup",
                E("UserAccounts", builtinPassword, E("LocalAccounts", Add("LocalAccount", E("Name", user), E("Group", "Administrators"), Password()))),
                E("OOBE", E("HideEULAPage", true), E("HideLocalAccountScreen", true), E("HideOEMRegistrationScreen", true),
                    E("HideOnlineAccountScreens", true), E("HideWirelessSetupInOOBE", true), E("ProtectYourPC", 3)),
                autoLogon ? E("AutoLogon", E("Enabled", true), E("Username", user), Password(), E("LogonCount", 1)) : null,
                E("FirstLogonCommands", Add("SynchronousCommand", E("Order", 1), E("CommandLine", firstLogon)))))));
    }

    internal static string ImageIndexScriptName(Guid token) => $"ExHV-{token:N}.cmd";

    private static string ImageIndexCommand(Guid token, WindowsInstallEdition edition)
    {
        string script = ImageIndexScriptName(token);
        string layout = edition.UsesPreloadSplitImage ? "preload" : "sources";
        return $@"cmd.exe /d /c for %D in (C D E F G H I J K L M N O P Q R S T U V W Y Z) do @if exist %D:\{script} call %D:\{script} {edition.Index.ToString(CultureInfo.InvariantCulture)} {layout}";
    }
}
