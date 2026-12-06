# Material Studio installer for VNyan
# - Looks for your VNyan folder (a running VNyan, VNyan's own log, Steam, installed apps,
#   itch), then lets you confirm it or open your VNyan folder yourself
# - Copies the plugin and its Unity editor scripts (used for shader packages and export)
# - Only asks for admin rights if your VNyan folder is actually write-protected
# Usage: double-click install.bat (or: powershell -File install.ps1)

param(
    [string]$Target = "",     # VNyan folder (skips the search and the folder picker)
    [switch]$Yes,             # answer yes to every question (unattended install)
    [switch]$ListFound,       # only print the VNyan folders the search finds, then exit
    [switch]$Elevated         # internal: set when relaunched with admin rights
)

$ErrorActionPreference = "Stop"
$plugin = "MaterialStudio"

function Ask([string]$question, [bool]$defaultYes) {
    if ($Yes) { return $true }
    $a = Read-Host $question
    if ($a -eq "") { return $defaultYes }
    return ($a -match "^[Yy]")
}

function Stop-Here([int]$code) {
    if (-not $Yes) { Read-Host "Press Enter to close" | Out-Null }
    exit $code
}

# ---- plugin versions, read from the DLL file without loading it ----
# Returns a [version], or $null when the version can't be told.
function Get-VNyanPluginVersion([string]$dll) {
    try {
        if (-not $dll -or -not (Test-Path -LiteralPath $dll -PathType Leaf)) { return $null }
        # newer builds carry their version as the file's product version, shown as "v1.2.2"
        $pv = [string](Get-Item -LiteralPath $dll).VersionInfo.ProductVersion
        if ($pv -cmatch '^v?([0-9]+\.[0-9]+\.[0-9]+)(?:[-+].*)?$') {
            $v = [version]$Matches[1]
            if ($v -gt [version]'0.0.0') { return $v }
        }
    } catch {}
    return (Read-VNyanVersionLiteral $dll)
}

# Older builds have no product version. Their VERSION constant sits in the DLL's user-string
# heap as an entry that is exactly "vX.Y.Z"; a version inside a longer sentence is ignored.
# Two different candidates means the answer is unknown.
function Read-VNyanVersionLiteral([string]$dll) {
    try {
        $fs = New-Object System.IO.FileStream($dll, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, ([System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete))
        try {
            $b = New-Object byte[] ([int]$fs.Length)
            $n = 0
            while ($n -lt $b.Length) {
                $r = $fs.Read($b, $n, $b.Length - $n)
                if ($r -le 0) { break }
                $n += $r
            }
        } finally { $fs.Dispose() }
        if ($n -ne $b.Length -or $b.Length -lt 512) { return $null }
        if ($b[0] -ne 0x4D -or $b[1] -ne 0x5A) { return $null }
        $pe = [BitConverter]::ToInt32($b, 0x3C)
        if ($pe -lt 0 -or $pe + 24 -gt $b.Length -or [BitConverter]::ToUInt32($b, $pe) -ne 0x4550) { return $null }
        $nsec = [int][BitConverter]::ToUInt16($b, $pe + 6)
        $osz = [int][BitConverter]::ToUInt16($b, $pe + 20)
        $opt = $pe + 24
        $magic = [BitConverter]::ToUInt16($b, $opt)
        if ($magic -eq 0x10B) { $dd = $opt + 96 } elseif ($magic -eq 0x20B) { $dd = $opt + 112 } else { return $null }
        $clr = [int64][BitConverter]::ToUInt32($b, $dd + 112)
        if ($clr -eq 0) { return $null }
        $secs = @()
        for ($i = 0; $i -lt $nsec; $i++) {
            $o = $opt + $osz + 40 * $i
            $secs += , @([int64][BitConverter]::ToUInt32($b, $o + 8), [int64][BitConverter]::ToUInt32($b, $o + 12), [int64][BitConverter]::ToUInt32($b, $o + 16), [int64][BitConverter]::ToUInt32($b, $o + 20))
        }
        $r2o = {
            param([int64]$rva)
            foreach ($s in $secs) {
                if ($rva -ge $s[1] -and $rva -lt $s[1] + [Math]::Max($s[0], $s[2])) { return [int]($rva - $s[1] + $s[3]) }
            }
            return -1
        }
        $co = & $r2o $clr
        if ($co -lt 0 -or $co + 16 -gt $b.Length) { return $null }
        $mo = & $r2o ([int64][BitConverter]::ToUInt32($b, $co + 8))
        if ($mo -lt 0 -or $mo + 20 -gt $b.Length -or [BitConverter]::ToUInt32($b, $mo) -ne 0x424A5342) { return $null }
        $p = $mo + 16 + [int][BitConverter]::ToUInt32($b, $mo + 12) + 2
        $ns = [int][BitConverter]::ToUInt16($b, $p)
        $p += 2
        $us = -1
        $usSize = 0
        for ($i = 0; $i -lt $ns; $i++) {
            $off = [int][BitConverter]::ToUInt32($b, $p)
            $sz = [int][BitConverter]::ToUInt32($b, $p + 4)
            $p += 8
            $start = $p
            $name = ''
            while ($b[$p] -ne 0) {
                $name += [char]$b[$p]
                $p++
                if ($name.Length -gt 32) { return $null }
            }
            $p = $start + (($name.Length + 4) -band -4)
            if ($name -ceq '#US') { $us = $mo + $off; $usSize = $sz }
        }
        if ($us -lt 0 -or $us + $usSize -gt $b.Length) { return $null }
        $found = @{}
        $p = $us + 1
        $end = $us + $usSize
        while ($p -lt $end) {
            $c = [int]$b[$p]
            if ($c -lt 0x80) { $len = $c; $hl = 1 }
            elseif (($c -band 0xC0) -eq 0x80) { $len = (($c -band 0x3F) -shl 8) -bor [int]$b[$p + 1]; $hl = 2 }
            elseif (($c -band 0xE0) -eq 0xC0) { $len = (($c -band 0x1F) -shl 24) -bor ([int]$b[$p + 1] -shl 16) -bor ([int]$b[$p + 2] -shl 8) -bor [int]$b[$p + 3]; $hl = 4 }
            else { break }
            if ($len -ge 13 -and $len -le 41 -and ($len % 2) -eq 1 -and $p + $hl + $len -le $end) {
                $s = [System.Text.Encoding]::Unicode.GetString($b, $p + $hl, $len - 1)
                if ($s -cmatch '^v[0-9]+\.[0-9]+\.[0-9]+$') { $found[$s] = $true }
            }
            $p += $hl + $len
        }
        if ($found.Count -eq 1) { return [version](@($found.Keys)[0].Substring(1)) }
        return $null
    } catch { return $null }
}

# ---- Soft Dent is optional: a calm note after install about the Soft dent tick ----
# $assemblies is the VNyan Items\Assemblies folder. Prints nothing when it can't tell.
function Show-SoftDentNote([string]$assemblies) {
    try {
        $link = "https://github.com/alienware377/VNyan-SoftBody-Suite"
        $seen = $false
        $best = $null
        if ($assemblies -and (Test-Path -LiteralPath $assemblies -PathType Container)) {
            foreach ($f in @(Get-ChildItem -LiteralPath $assemblies -Recurse -Filter "SoftDent.dll" -File -ErrorAction SilentlyContinue)) {
                $seen = $true
                $v = Get-VNyanPluginVersion $f.FullName
                if ($v -and (($null -eq $best) -or $v -gt $best)) { $best = $v }
            }
        }
        if (-not $seen) {
            Write-Host ""
            Write-Host "Note: the Soft dent tick needs the Soft Dent plugin, which comes with Soft Body Suite." -ForegroundColor Gray
            Write-Host "Without it the tick does nothing you can see. Get Soft Body Suite v3.3.0 or newer:" -ForegroundColor Gray
            Write-Host $link -ForegroundColor Gray
            Write-Host ""
        } elseif ($null -eq $best) {
            return
        } elseif ($best -lt [version]'3.3.0') {
            Write-Host ""
            Write-Host ("Note: you have Soft Dent v{0}. It works with this Material Studio. Soft Dent v3.3.0 or newer" -f $best) -ForegroundColor Gray
            Write-Host "uses the faster dent. It comes with Soft Body Suite:" -ForegroundColor Gray
            Write-Host $link -ForegroundColor Gray
            Write-Host ""
        } else {
            Write-Host ""
            Write-Host ("Soft Dent v{0} found, so the Soft dent tick will work." -f $best) -ForegroundColor Gray
            Write-Host ""
        }
    } catch {}
}

# ---- find VNyan by itself (it has no installer, so there is no fixed place to look) ----
function Find-VNyan {
    $found = New-Object System.Collections.Generic.List[string]
    $add = {
        param($dir)
        if (-not $dir) { return }
        try { $dir = [IO.Path]::GetFullPath(([string]$dir -replace '/', '\').TrimEnd('\')) } catch { return }
        if ((Test-Path -LiteralPath (Join-Path $dir "VNyan.exe")) -and -not $found.Contains($dir)) { $found.Add($dir) }
    }

    # 1. a VNyan that is open right now
    try { Get-Process -Name "VNyan" -ErrorAction SilentlyContinue | ForEach-Object { if ($_.Path) { & $add (Split-Path $_.Path) } } } catch {}

    # 2. VNyan's own log remembers where it ran from last time
    $logDir = Join-Path $env:USERPROFILE "AppData\LocalLow\Suvidriel\VNyan"
    foreach ($log in @("Player.log", "Player-prev.log")) {
        try {
            $p = Join-Path $logDir $log
            if (Test-Path -LiteralPath $p) {
                foreach ($line in (Get-Content -LiteralPath $p -TotalCount 80)) {
                    if ($line -match "Mono path\[0\] = '(.+?)[\\/]VNyan_Data[\\/]Managed'") { & $add $Matches[1]; break }
                }
            }
        } catch {}
    }

    # 3. Steam libraries
    try {
        $steam = (Get-ItemProperty "HKCU:\Software\Valve\Steam" -ErrorAction SilentlyContinue).SteamPath
        if ($steam) {
            $libs = @($steam)
            $vdf = Join-Path $steam "steamapps\libraryfolders.vdf"
            if (Test-Path -LiteralPath $vdf) {
                foreach ($m in [regex]::Matches((Get-Content -LiteralPath $vdf -Raw), '"path"\s+"([^"]+)"')) {
                    $libs += ($m.Groups[1].Value -replace '\\\\', '\')
                }
            }
            foreach ($lib in $libs) { & $add (Join-Path $lib "steamapps\common\VNyan") }
        }
    } catch {}

    # 4. anything Windows lists under installed apps
    foreach ($root in @("HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall",
                        "HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall",
                        "HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall")) {
        try {
            Get-ChildItem $root -ErrorAction SilentlyContinue | ForEach-Object {
                $k = Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue
                if ($k -and $k.DisplayName -like "*VNyan*" -and $k.InstallLocation) { & $add $k.InstallLocation }
            }
        } catch {}
    }

    # 5. the itch.io app
    try {
        $itch = Join-Path $env:APPDATA "itch\apps"
        if (Test-Path -LiteralPath $itch) {
            Get-ChildItem -LiteralPath $itch -Directory -Filter "*vnyan*" -ErrorAction SilentlyContinue | ForEach-Object {
                & $add $_.FullName
                Get-ChildItem -LiteralPath $_.FullName -Directory -ErrorAction SilentlyContinue | ForEach-Object { & $add $_.FullName }
            }
        }
    } catch {}

    return $found.ToArray()
}

# A folder near the right one still counts: VNyan_Data or Items picked by mistake (walk up),
# or the folder that holds the VNyan folder (look one level down).
function Resolve-VNyanFolder([string]$dir) {
    if (-not $dir) { return $null }
    $d = $dir
    for ($i = 0; $i -lt 4 -and $d; $i++) {
        if (Test-Path -LiteralPath (Join-Path $d "VNyan.exe")) { return $d }
        $d = Split-Path $d -Parent
    }
    $child = Get-ChildItem -LiteralPath $dir -Directory -ErrorAction SilentlyContinue |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName "VNyan.exe") } | Select-Object -First 1
    if ($child) { return $child.FullName }
    return $null
}

if ($ListFound) {
    $f = @(Find-VNyan)
    if ($f.Count -eq 0) { Write-Host "No VNyan folder found." } else { $f | ForEach-Object { Write-Host $_ } }
    exit 0
}

# ---- locate the plugin files next to this script (release zip layout OR repo layout) ----
$here = Split-Path -Parent $PSCommandPath
$payload = $null
foreach ($base in @($here, (Join-Path $here "dist"))) {
    if (Test-Path -LiteralPath (Join-Path $base "$plugin\$plugin.dll")) { $payload = Join-Path $base $plugin; break }
}
if (-not $payload) {
    Write-Host "ERROR: the $plugin folder wasn't found next to this script." -ForegroundColor Red
    Write-Host "Unzip the whole download first, then run install.bat from inside the unzipped folder."
    Stop-Here 1
}

# ---- pick the VNyan folder ----
if (-not $Target) {
    Write-Host ""
    Write-Host "Material Studio installer" -ForegroundColor Cyan
    Write-Host "-------------------------"
    Write-Host "Looking for VNyan..."
    $found = @(Find-VNyan)
    if ($found.Count -eq 1) {
        Write-Host ("Found VNyan at: " + $found[0])
        if (Ask "Install there? [Y] yes / [n] open a different folder" $true) { $Target = $found[0] }
    } elseif ($found.Count -gt 1) {
        Write-Host "Found VNyan in more than one place:"
        for ($i = 0; $i -lt $found.Count; $i++) { Write-Host ("  [{0}] {1}" -f ($i + 1), $found[$i]) }
        if ($Yes) { $Target = $found[0] }
        else {
            $a = Read-Host "Type a number to install there, or just press Enter to open a different folder"
            $n = 0
            if ([int]::TryParse($a, [ref]$n) -and $n -ge 1 -and $n -le $found.Count) { $Target = $found[$n - 1] }
        }
    } else {
        Write-Host "Couldn't find VNyan automatically."
    }

    if (-not $Target) {
        if ($Yes) { Write-Host "ERROR: no VNyan folder found. Run again with -Target <your VNyan folder>." -ForegroundColor Red; exit 1 }
        Write-Host ""
        Write-Host "Please open your VNyan folder (the one with VNyan.exe inside it)."
        Add-Type -AssemblyName System.Windows.Forms | Out-Null
        $dlg = New-Object System.Windows.Forms.FolderBrowserDialog
        $dlg.Description = "Open your VNyan folder (the one with VNyan.exe inside it)"
        $dlg.ShowNewFolderButton = $false
        if ($found.Count -gt 0) { $dlg.SelectedPath = $found[0] }
        $owner = New-Object System.Windows.Forms.Form
        $owner.TopMost = $true   # otherwise the picker can open hidden behind this window
        $ok = $dlg.ShowDialog($owner)
        $owner.Dispose()
        if ($ok -ne [System.Windows.Forms.DialogResult]::OK) { Write-Host "Cancelled."; Stop-Here 1 }
        $Target = $dlg.SelectedPath
    }
}

# ---- sanity-check the chosen folder ----
$resolved = Resolve-VNyanFolder $Target
if ($resolved) { $Target = $resolved }
else {
    Write-Host ""
    Write-Host "There's no VNyan.exe in '$Target'." -ForegroundColor Yellow
    if (-not (Ask "Install there anyway? [y/N]" $false)) { Write-Host "Cancelled."; Stop-Here 1 }
}
$assemblies = Join-Path $Target "Items\Assemblies"

# ---- VNyan locks plugin files while it's open ----
while (Get-Process -Name "VNyan" -ErrorAction SilentlyContinue) {
    Write-Host ""
    Write-Host "VNyan is open and locks its plugin files. Please close it first." -ForegroundColor Yellow
    if ($Yes) { exit 1 }
    Read-Host "Press Enter once VNyan is closed" | Out-Null
}

# ---- admin rights only if the folder really needs them ----
function Test-Writable([string]$dir) {
    try {
        if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
        $probe = Join-Path $dir ("_probe_" + [Guid]::NewGuid().ToString("N") + ".tmp")
        [IO.File]::WriteAllText($probe, "x")
        Remove-Item -LiteralPath $probe -Force
        return $true
    } catch { return $false }
}

$writable = Test-Writable $assemblies
if (-not $writable) {
    if ($Elevated) {
        Write-Host "ERROR: still can't write to '$assemblies', even with admin rights." -ForegroundColor Red
        Stop-Here 1
    }
    Write-Host ""
    Write-Host "Your VNyan folder is write-protected. Asking Windows for admin rights..." -ForegroundColor Yellow
    # Admin windows can't always see the drive this was unzipped on (mapped, network or cloud
    # drives), so hand them a copy in a folder every account can read.
    $stage = Join-Path $env:ProgramData ("MaterialStudioInstall_" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
    New-Item -ItemType Directory -Force -Path (Join-Path $stage $plugin) | Out-Null
    Copy-Item -Path (Join-Path $payload "*") -Destination (Join-Path $stage $plugin) -Force -Recurse
    Copy-Item -LiteralPath $PSCommandPath -Destination (Join-Path $stage "install.ps1") -Force
    $argList = @("-NoProfile", "-ExecutionPolicy", "Bypass",
        "-File", "`"$(Join-Path $stage 'install.ps1')`"", "-Target", "`"$Target`"", "-Elevated")
    if ($Yes) { $argList += "-Yes" }
    try { Start-Process powershell -Verb RunAs -ArgumentList $argList }
    catch { Write-Host "Admin rights were declined, so nothing was installed." -ForegroundColor Yellow; Stop-Here 1 }
    exit 0
}

# ---- install ----
Write-Host ""
$dstDir = Join-Path $assemblies $plugin
New-Item -ItemType Directory -Force -Path $dstDir | Out-Null
foreach ($f in @("$plugin.dll", "$plugin.vnobj")) {
    $from = Join-Path $payload $f
    $to = Join-Path $dstDir $f
    Copy-Item -LiteralPath $from -Destination $to -Force
    try { Unblock-File -LiteralPath $to } catch {}
    if ((Get-FileHash -LiteralPath $from).Hash -ne (Get-FileHash -LiteralPath $to).Hash) {
        Write-Host "ERROR: $f didn't copy correctly." -ForegroundColor Red
        Stop-Here 1
    }
}
# the Unity editor scripts the plugin copies into Unity projects (shader packages, export)
$toolSrc = Join-Path $payload "UnityToolset"
$toolDst = Join-Path $dstDir "UnityToolset"
if (Test-Path -LiteralPath $toolSrc) {
    if (Test-Path -LiteralPath $toolDst) { Remove-Item -LiteralPath $toolDst -Recurse -Force }
    Copy-Item -LiteralPath $toolSrc -Destination $toolDst -Recurse -Force
    $n1 = @(Get-ChildItem -LiteralPath $toolSrc -Recurse -File).Count
    $n2 = @(Get-ChildItem -LiteralPath $toolDst -Recurse -File).Count
    if ($n1 -ne $n2) { Write-Host "ERROR: the Unity editor scripts didn't copy completely." -ForegroundColor Red; Stop-Here 1 }
}
Write-Host ("  installed " + $plugin + " to " + $dstDir) -ForegroundColor Green

# the admin copy made above is no longer needed
if ($Elevated -and $here -like (Join-Path $env:ProgramData "MaterialStudioInstall_*")) {
    try { Remove-Item -LiteralPath $here -Recurse -Force } catch {}
}

Write-Host ""
Write-Host "Done!" -ForegroundColor Cyan
Write-Host "Start VNyan and open Material Studio from the plugins menu."
Write-Host "Live editing needs nothing else. Shader packages, Poiyomi lock/unlock, new shader"
Write-Host "features and .vsfavatar export also need Unity 2019.4.31f1 (Unity Hub) and your"
Write-Host "VSF SDK Unity project. See README.md."
Write-Host "Docs: https://github.com/alienware377/VNyan-Material-Studio"
Show-SoftDentNote $assemblies
Stop-Here 0
