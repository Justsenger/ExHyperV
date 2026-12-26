using System.Text;
using System.Xml.Linq;

namespace ExHyperV.Services;

// Stock Setup's key-to-edition lookup needs metadata which some otherwise deployable
// Windows images omit. Apply the selected index inside the original media's WinPE.
internal static class ImageIndexDeployment
{
    internal const string InstalledDirectory = "ExHyperV";

    internal static (XDocument Installed, IReadOnlyDictionary<string, byte[]> BootFiles) Prepare(
        XDocument answer, Guid token, int generation)
    {
        if (generation is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(generation));
        var installed = new XDocument(answer);
        var root = installed.Root!;
        var pe = root.Elements(root.Name.Namespace + "settings").Single(e => (string?)e.Attribute("pass") == "windowsPE");
        pe.Remove();
        var boot = new XDocument(new XElement(root.Name, root.Attributes(), pe));
        using var buffer = new MemoryStream();
        boot.Save(buffer);
        string partition = generation == 2 ? UefiPartitions : BiosPartitions;
        string firmware = generation == 2 ? "UEFI" : "BIOS";
        return (installed, new Dictionary<string, byte[]>
        {
            ["Autounattend.xml"] = buffer.ToArray(),
            ["partition.txt"] = DosText(partition),
            [UnattendAnswerBuilder.ImageIndexScriptName(token)] = DosText(Apply.Replace("@FIRMWARE@", firmware))
        });
    }

    private static byte[] DosText(string text) => Encoding.ASCII.GetBytes(text.ReplaceLineEndings("\r\n") + "\r\n");

    // The host has pinned the newly created blank VHDX and verified that it is the
    // only hard disk. DiskPart stops on its first error. Only format partitions this
    // invocation just created; never clean a disk or select a pre-existing partition.
    private const string UefiPartitions = """
        select disk 0
        convert gpt
        create partition efi size=260
        format quick fs=fat32 label=System
        assign letter=S
        create partition msr size=16
        create partition primary
        format quick fs=ntfs label=Windows
        assign letter=W
        exit
        """;

    private const string BiosPartitions = """
        select disk 0
        convert mbr
        create partition primary size=500
        format quick fs=ntfs label=System
        active
        assign letter=S
        create partition primary
        format quick fs=ntfs label=Windows
        assign letter=W
        exit
        """;

    private const string Apply = """
        @echo off
        setlocal EnableExtensions DisableDelayedExpansion
        set "source="
        set "split="
        set "count=0"
        if "%2"=="sources" (
            set "image=sources\install"
            set "extensions=wim esd swm"
        ) else if "%2"=="preload" (
            set "image=preload\base"
            set "extensions=swm"
        ) else exit /b 30
        for %%D in (C D E F G H I J K L M N O P Q R S T U V W Y Z) do (
            for %%F in (%extensions%) do if exist "%%D:\%image%.%%F" (
                set "source=%%D:\%image%.%%F"
                set /a count+=1 >nul
                if /i "%%F"=="swm" set "split=/SWMFile:%%D:\%image%*.swm"
            )
        )
        if not "%count%"=="1" exit /b 31
        if exist W:\. exit /b 32
        if exist S:\. exit /b 33
        if not exist "%~dp0ExHyperV\Autounattend.xml" exit /b 34
        diskpart.exe /s "%~dp0partition.txt" >X:\ExHyperV-partition.log 2>&1
        if errorlevel 1 exit /b 35
        if not exist W:\. exit /b 36
        if not exist S:\. exit /b 37
        mkdir W:\ExHyperV-Scratch || exit /b 38
        dism.exe /Apply-Image /ImageFile:"%source%" %split% /Index:%1 /ApplyDir:W:\ /ScratchDir:W:\ExHyperV-Scratch /LogPath:W:\ExHyperV-Scratch\apply.log
        if errorlevel 1 exit /b 40
        if not exist W:\Windows\System32\config\SYSTEM exit /b 41
        if not exist W:\Windows\Panther mkdir W:\Windows\Panther
        copy /y "%~dp0ExHyperV\Autounattend.xml" W:\Windows\Panther\Unattend.xml >nul || exit /b 42
        W:\Windows\System32\bcdboot.exe W:\Windows /s S: /f @FIRMWARE@ >W:\ExHyperV-Scratch\boot.log 2>&1
        if errorlevel 1 exit /b 43
        wpeutil.exe reboot
        """;
}
