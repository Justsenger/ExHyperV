namespace ExHyperV.App.Backend.Local;

internal static partial class LocalConsoleAppCatalog
{
    // Zero-module-load guest query sent over AF_HYPERV to vmicvmsession.
    // 1. Ensures built-in Windows TermService fInheritAutoLogon=1 on the VMBus Enhanced listener
    //    and TSAppAllowList\fDisabledAllowList=1 so RemoteApp launches without manual guest GPO setup.
    // 2. Streams launchable shell:AppsFolder entries immediately via pure .NET COM + StringBuilder JSON.
    // 3. Classifies installed / built-in / system tools via OS metadata (no name matching),
    //    resolves UWP/Win32 icons directly, and falls back to native IShellItemImageFactory (32bpp ARGB) for sparse/exotic packages.
    private const string GuestCatalogScript = """
$ErrorActionPreference='Stop'
try {
    $k=[Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\31C5CE94259D4006A9E4',$true)
    if($null -eq $k){$k=[Microsoft.Win32.Registry]::LocalMachine.CreateSubKey('SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\31C5CE94259D4006A9E4')}
    if($null -ne $k){
        if([int]$k.GetValue('fInheritAutoLogon',0) -ne 1){$k.SetValue('fInheritAutoLogon',1,[Microsoft.Win32.RegistryValueKind]::DWord)}
        $k.Dispose()
    }
} catch {}
try {
    $ak=[Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SOFTWARE\Microsoft\Windows NT\CurrentVersion\Terminal Server\TSAppAllowList',$true)
    if($null -eq $ak){$ak=[Microsoft.Win32.Registry]::LocalMachine.CreateSubKey('SOFTWARE\Microsoft\Windows NT\CurrentVersion\Terminal Server\TSAppAllowList')}
    if($null -ne $ak){
        if([int]$ak.GetValue('fDisabledAllowList',0) -ne 1){$ak.SetValue('fDisabledAllowList',1,[Microsoft.Win32.RegistryValueKind]::DWord)}
        $ak.Dispose()
    }
} catch {}

function EscJson([string]$s){
    if([string]::IsNullOrEmpty($s)){return ''}
    return $s.Replace('\','\\').Replace('"','\"').Replace("`r",'\r').Replace("`n",'\n').Replace("`t",'\t')
}

$shell=[Activator]::CreateInstance([Type]::GetTypeFromProgID('Shell.Application'))
$folder=$shell.NameSpace('shell:AppsFolder')
$entries=@{}
$names=[Collections.Generic.List[string]]::new()
$ids=[Collections.Generic.List[string]]::new()
$sb=[Text.StringBuilder]::new(8192)
[void]$sb.Append('[')
$first=$true
foreach($entry in $folder.Items()){
    $id=[string]$entry.ExtendedProperty('System.AppUserModel.ID')
    $name=[string]$entry.Name
    if(!$id -or !$name -or $entries.ContainsKey($id)){continue}
    $entries[$id]=$entry
    $names.Add($name)
    $ids.Add($id)
    if(!$first){[void]$sb.Append(',')}
    $first=$false
    [void]$sb.Append('{"Name":"').Append((EscJson $name)).Append('","Id":"').Append((EscJson $id)).Append('","Icon":""}')
    if($entries.Count -ge 1024){break}
}
[void]$sb.Append(']')
$sb.ToString()
if($ids.Count -eq 0){return}

[void][Reflection.Assembly]::Load('System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a')
$packages=@{}
try {
    $rk=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages')
    if($null -ne $rk){
        foreach($subName in $rk.GetSubKeyNames()){
            $sk=$rk.OpenSubKey($subName)
            if($null -eq $sk){continue}
            $root=[string]$sk.GetValue('PackageRootFolder','')
            $sk.Dispose()
            if(!$root){continue}
            $u1=$subName.IndexOf('_')
            $u2=$subName.LastIndexOf('_')
            if($u1 -gt 0 -and $u2 -gt $u1){
                $fam=$subName.Substring(0,$u1)+'_'+$subName.Substring($u2+1)
                if(!$packages.ContainsKey($fam)){$packages[$fam]=[Collections.Generic.List[string]]::new()}
                if(!$packages[$fam].Contains($root)){$packages[$fam].Add($root)}
            }
        }
        $rk.Dispose()
    }
} catch {}

$sysUwp=@{}
foreach($regPath in 'SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\InboxApplications','SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\Applications'){
    try {
        $ak=[Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($regPath)
        if($null -ne $ak){
            foreach($n in $ak.GetSubKeyNames()){
                $u1=$n.IndexOf('_');$u2=$n.LastIndexOf('_')
                if($u1 -gt 0 -and $u2 -gt $u1){$sysUwp[$n.Substring(0,$u1)+'_'+$n.Substring($u2+1)]=$true}
            }
            $ak.Dispose()
        }
    } catch {}
}
$winDir=$env:SystemRoot.TrimEnd('\')+'\'
$tiSid='S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464'
$lockedRoots=[Collections.Generic.List[string]]::new()
$lockedFiles=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach($uPath in 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall','SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall'){
    try {
        $uk=[Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($uPath)
        if($null -ne $uk){
            foreach($subName in $uk.GetSubKeyNames()){
                $sk=$uk.OpenSubKey($subName)
                if($null -eq $sk){continue}
                try {
                    if(([int]$sk.GetValue('NoRemove',0) -eq 1) -or ([int]$sk.GetValue('SystemComponent',0) -eq 1)){
                        $loc=([string]$sk.GetValue('InstallLocation','')).Trim().Trim('"').TrimEnd('\')
                        if($loc.Length -gt 3 -and $loc[1] -eq ':'){$lockedRoots.Add($loc+'\')}
                        $di=([string]$sk.GetValue('DisplayIcon','')).Trim()
                        if($di){
                            $comma=$di.LastIndexOf(',')
                            if($comma -gt 0){$di=$di.Substring(0,$comma)}
                            $di=$di.Trim().Trim('"')
                            if($di.Length -gt 3 -and $di[1] -eq ':'){[void]$lockedFiles.Add($di)}
                        }
                    }
                } finally { $sk.Dispose() }
            }
            $uk.Dispose()
        }
    } catch {}
}

$manifests=@{}
$mgmtIcons=$null

function Get-LogoRel($installDir, $subId) {
    if(!$manifests.ContainsKey($installDir)){
        $map=@{}
        $mPath=[IO.Path]::Combine($installDir,'AppxManifest.xml')
        if([IO.File]::Exists($mPath)){
            try {
                $doc=[Xml.XmlDocument]::new()
                $doc.Load($mPath)
                foreach($appNode in $doc.GetElementsByTagName('Application')){
                    $aid=$appNode.GetAttribute('Id')
                    if(!$aid){continue}
                    $rel=''
                    foreach($ch in $appNode.ChildNodes){
                        if($ch.LocalName -eq 'VisualElements'){
                            $rel=$ch.GetAttribute('Square44x44Logo')
                            if(!$rel){$rel=$ch.GetAttribute('Square150x150Logo')}
                            break
                        }
                    }
                    if($rel){$map[$aid]=$rel}
                }
            } catch {}
        }
        $manifests[$installDir]=$map
    }
    return $manifests[$installDir][$subId]
}

function Read-LogoPngB64($dir, $stem) {
    if(![IO.Directory]::Exists($dir)){return ''}
    $available=@{}
    $largest=$null
    foreach($cand in [IO.DirectoryInfo]::new($dir).EnumerateFiles("$stem*.png")){
        $base=[IO.Path]::GetFileNameWithoutExtension($cand.Name)
        $available[$base]=$cand
        if($null -eq $largest -or $cand.Length -gt $largest.Length){$largest=$cand}
    }
    $chosen=$null
    foreach($suffix in '.targetsize-96_altform-unplated','.targetsize-96','.targetsize-80_altform-unplated','.targetsize-64_altform-unplated','.targetsize-64','.scale-200','.scale-150','.targetsize-48_altform-unplated','.targetsize-48','.scale-100',''){
        if($available.ContainsKey($stem+$suffix)){$chosen=$available[$stem+$suffix];break}
    }
    if($null -eq $chosen){$chosen=$largest}
    if($null -eq $chosen){return ''}
    try {
        $bytes=[IO.File]::ReadAllBytes($chosen.FullName)
        if($bytes.Length -ge 33 -and $bytes.Length -le 65536 -and
           $bytes[0] -eq 0x89 -and $bytes[1] -eq 0x50 -and $bytes[2] -eq 0x4E -and $bytes[3] -eq 0x47 -and
           $bytes[12] -eq 0x49 -and $bytes[13] -eq 0x48 -and $bytes[14] -eq 0x44 -and $bytes[15] -eq 0x52){
            $w=($bytes[16] -shl 24) -bor ($bytes[17] -shl 16) -bor ($bytes[18] -shl 8) -bor $bytes[19]
            $h=($bytes[20] -shl 24) -bor ($bytes[21] -shl 16) -bor ($bytes[22] -shl 8) -bor $bytes[23]
            if($w -gt 0 -and $w -le 96 -and $h -gt 0 -and $h -le 96){return [Convert]::ToBase64String($bytes)}
        }
    } catch {}
    $img=$null;$mem=$null
    try {
        $img=[Drawing.Bitmap]::FromFile($chosen.FullName)
        if($img.Width -gt 96 -or $img.Height -gt 96){$s=[Drawing.Bitmap]::new($img,96,96);$img.Dispose();$img=$s}
        $mem=[IO.MemoryStream]::new()
        $img.Save($mem,[Drawing.Imaging.ImageFormat]::Png)
        if($mem.Length -le 65536){return [Convert]::ToBase64String($mem.ToArray())}
    } catch {} finally {
        if($mem){$mem.Dispose()}
        if($img){$img.Dispose()}
    }
    return ''
}

function Get-UwpIconB64($family, $subId) {
    $roots=$packages[$family]
    if(!$roots){return ''}
    foreach($installDir in $roots){
        $rel=Get-LogoRel $installDir $subId
        if(!$rel){continue}
        $file=[IO.Path]::Combine($installDir,$rel)
        $b64=Read-LogoPngB64 ([IO.Path]::GetDirectoryName($file)) ([IO.Path]::GetFileNameWithoutExtension($file))
        if($b64){return $b64}
    }
    return ''
}

$icons=[string[]]::new($ids.Count)
$cats=[int[]]::new($ids.Count)
$missing=[Collections.Generic.List[int]]::new()
for($i=0; $i -lt $ids.Count; $i++){
    $id=$ids[$i]
    $b64=''
    $cat=0
    try {
        if($id.Contains('!')){
            $parts=$id.Split('!',2)
            if($sysUwp.ContainsKey($parts[0])){$cat=1}
            $b64=Get-UwpIconB64 $parts[0] $parts[1]
        } else {
            $entry=$entries[$id]
            $rawTarget=[string]$entry.ExtendedProperty('System.Link.TargetParsingPath')
            $file=$rawTarget
            if($id -eq 'Microsoft.Windows.Explorer'){$file=[IO.Path]::Combine($env:windir,'explorer.exe')}
            elseif($id -eq 'Microsoft.Windows.ControlPanel'){$file=[IO.Path]::Combine($env:windir,'System32\control.exe')}
            elseif($id -eq 'Microsoft.Windows.Shell.RunDialog'){$file=[IO.Path]::Combine($env:windir,'System32\rundll32.exe')}
            $target=if($rawTarget){$rawTarget}else{$file}
            if($target.StartsWith($winDir,[StringComparison]::OrdinalIgnoreCase) -or $target.StartsWith('::{')){
                $cat=2
            } elseif(!$target -and ($id.StartsWith('{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\',[StringComparison]::OrdinalIgnoreCase) -or $id.StartsWith('{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}\',[StringComparison]::OrdinalIgnoreCase) -or $id.StartsWith('{F38BF404-1D43-42F2-9305-67DE0B28FC23}\',[StringComparison]::OrdinalIgnoreCase))){
                $cat=2
            } elseif($target -and $target.Length -gt 3 -and $target[1] -eq ':' -and [IO.File]::Exists($target)){
                try {
                    if([IO.File]::GetAccessControl($target).GetOwner([Security.Principal.SecurityIdentifier]).Value -eq $tiSid){$cat=2}
                } catch {}
                if($cat -eq 0){
                    if($lockedFiles.Contains($target)){$cat=1}
                    else {
                        foreach($lr in $lockedRoots){
                            if($target.StartsWith($lr,[StringComparison]::OrdinalIgnoreCase)){$cat=1;break}
                        }
                    }
                }
            }
            if($file -like '*.msc'){
                if($null -eq $mgmtIcons){
                    $mgmtIcons=@{}
                    $tools=[Environment]::GetFolderPath('CommonAdminTools')
                    if($tools -and [IO.Directory]::Exists($tools)){
                        $ws=[Activator]::CreateInstance([Type]::GetTypeFromProgID('WScript.Shell'))
                        foreach($lnk in [IO.Directory]::EnumerateFiles($tools,'*.lnk')){
                            try {
                                $sc=$ws.CreateShortcut($lnk)
                                if($sc.TargetPath -like '*.msc' -and $sc.IconLocation){
                                    $mgmtIcons[$sc.TargetPath]=[Environment]::ExpandEnvironmentVariables(($sc.IconLocation -split ',')[0])
                                }
                            } catch {}
                        }
                    }
                }
                if($mgmtIcons.ContainsKey($file)){$file=$mgmtIcons[$file]}
                else{$file=[IO.Path]::Combine($env:windir,'System32\mmc.exe')}
            }
            if($file -and $file.Length -gt 3 -and $file[1] -eq ':' -and [IO.File]::Exists($file)){
                $icon=[Drawing.Icon]::ExtractAssociatedIcon($file)
                if($null -ne $icon){
                    $bmp=$icon.ToBitmap()
                    $mem=[IO.MemoryStream]::new()
                    try {
                        $bmp.Save($mem,[Drawing.Imaging.ImageFormat]::Png)
                        if($mem.Length -le 65536){$b64=[Convert]::ToBase64String($mem.ToArray())}
                    } finally {
                        $mem.Dispose();$bmp.Dispose();$icon.Dispose()
                    }
                }
            }
        }
    } catch {}
    $icons[$i]=$b64
    $cats[$i]=$cat
    if(!$b64){$missing.Add($i)}
}

if($missing.Count -gt 0){
    try {
        if(-not ('ExHvShellIcon' -as [type])){
            Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;using System.Drawing;using System.Drawing.Imaging;using System.IO;using System.Runtime.InteropServices;
public static class ExHvShellIcon {
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }
    [StructLayout(LayoutKind.Sequential)] struct BIH { public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount; public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant; }
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISIIF { [PreserveSig] int GetImage(SIZE sz, int flags, out IntPtr hbm); }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHCreateItemFromParsingName(string p, IntPtr bc, ref Guid id, out ISIIF f);
    [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int cb, out BITMAP bm);
    [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint s, uint l, byte[] bits, ref BIH bi, uint u);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    public static string GetB64(string aumid) {
        Guid g = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"); ISIIF f;
        if (SHCreateItemFromParsingName("shell:AppsFolder\\" + aumid, IntPtr.Zero, ref g, out f) != 0 || f == null) return "";
        try {
            IntPtr hbm;
            if (f.GetImage(new SIZE { cx = 96, cy = 96 }, 5, out hbm) != 0 || hbm == IntPtr.Zero)
                if (f.GetImage(new SIZE { cx = 96, cy = 96 }, 1, out hbm) != 0 || hbm == IntPtr.Zero) return "";
            try {
                BITMAP bm; if (GetObject(hbm, Marshal.SizeOf(typeof(BITMAP)), out bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight <= 0) return "";
                int w = bm.bmWidth, h = bm.bmHeight; byte[] px = new byte[w * h * 4];
                BIH bi = new BIH { biSize = (uint)Marshal.SizeOf(typeof(BIH)), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
                IntPtr dc = GetDC(IntPtr.Zero);
                try { if (GetDIBits(dc, hbm, 0, (uint)h, px, ref bi, 0) == 0) return ""; } finally { ReleaseDC(IntPtr.Zero, dc); }
                bool hasAlpha = false; for (int i = 3; i < px.Length; i += 4) if (px[i] != 0) { hasAlpha = true; break; }
                if (!hasAlpha) for (int i = 3; i < px.Length; i += 4) px[i] = 255;
                using (var raw = new Bitmap(w, h, PixelFormat.Format32bppPArgb)) {
                    var bd = raw.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                    try { Marshal.Copy(px, 0, bd.Scan0, px.Length); } finally { raw.UnlockBits(bd); }
                    Bitmap dst = (w > 96 || h > 96) ? new Bitmap(raw, 96, 96) : raw;
                    try {
                        using (var ms = new MemoryStream()) {
                            dst.Save(ms, ImageFormat.Png);
                            return ms.Length <= 65536 ? Convert.ToBase64String(ms.ToArray()) : "";
                        }
                    } finally { if (!ReferenceEquals(dst, raw)) dst.Dispose(); }
                }
            } finally { DeleteObject(hbm); }
        } finally { Marshal.ReleaseComObject(f); }
    }
}
'@
        }
        foreach($idx in $missing){
            try { $icons[$idx]=[ExHvShellIcon]::GetB64($ids[$idx]) } catch {}
        }
    } catch {}
}

$sb2=[Text.StringBuilder]::new(262144)
[void]$sb2.Append('[')
for($i=0; $i -lt $ids.Count; $i++){
    if($i -gt 0){[void]$sb2.Append(',')}
    [void]$sb2.Append('{"Name":"').Append((EscJson $names[$i])).Append('","Id":"').Append((EscJson $ids[$i])).Append('","Icon":"').Append($icons[$i]).Append('","Category":').Append($cats[$i]).Append('}')
}
[void]$sb2.Append(']')
$sb2.ToString()
""";
}
