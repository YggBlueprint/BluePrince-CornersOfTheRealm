[CmdletBinding()]
param(
    [string]$GameDir = "",
    [string]$Version = "",
    [string]$QuickSaveDll = "",
    [switch]$SkipAudits,
    [switch]$SkipPaks,
    [switch]$NoVideos,
    [switch]$NoRestore
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

$expansionRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$workspaceRoot = (Resolve-Path (Join-Path $expansionRoot "..")).Path
$distDir = Join-Path $expansionRoot "dist"
# Build Alpha Release .pak archives into a separate staging folder so dev/Debug
# archives in CornersOfTheRealm/dist/paks/ keep all 9 B2 Orindian Ruins rooms intact.
$paksDir = Join-Path $distDir "release_paks"
$releaseDllsDir = Join-Path $distDir "release"

# ==============================================================================
# BETA RELEASE EXCLUSION
# ==============================================================================
# Pass `--alpha-release` to `build_paks.py` to exclude unfinished 1.0 rooms,
# cards, and ending cinematics from Beta Release .pak archives.

$projects = @(
    @{
        Key     = "framework"
        Name    = "YggBp-Framework"
        Csproj  = Join-Path $expansionRoot "Framework\BluePrinceFramework.csproj"
        OutDir  = Join-Path $expansionRoot "Framework\bin\Release\net6.0"
        DllName = "YggBp-Framework.dll"
    },
    @{
        Key     = "rooms"
        Name    = "YggBp-Rooms"
        Csproj  = Join-Path $expansionRoot "RoomFramework\BluePrinceRooms.csproj"
        OutDir  = Join-Path $expansionRoot "RoomFramework\bin\Release\net6.0"
        DllName = "YggBp-Rooms.dll"
    },
    @{
        Key     = "expansion"
        Name    = "YggBp-CornersOfTheRealm"
        Csproj  = Join-Path $expansionRoot "SigilExpansion\BluePrinceExpansion.csproj"
        OutDir  = Join-Path $expansionRoot "SigilExpansion\bin\Release\net6.0"
        DllName = "YggBp-CornersOfTheRealm.dll"
    }
)

$expectedPaks = @(
    "expansion_ui.pak",
    "expansion_props.pak",
    "zone_reddington.pak",
    "zone_belvedere.pak",
    "zone_west_spring_cistern.pak",
    "expansion_rooms.pak"
)
if (-not $NoVideos) {
    $expectedPaks += "expansion_videos.pak"
}

$resolvedQuickSaveDll = ""
if (-not [string]::IsNullOrWhiteSpace($QuickSaveDll)) {
    if (-not (Test-Path $QuickSaveDll)) {
        throw "QuickSave DLL not found at '$QuickSaveDll'."
    }
    $resolvedQuickSaveDll = (Resolve-Path $QuickSaveDll).Path
    Write-Host "==> Bundling YggBp-QuickSave.dll from '$resolvedQuickSaveDll' (HAS_QUICKSAVE enabled)."
}

# 1. Pre-build static audits (IL2CPP perf, room contract, cross-repo refs)
if (-not $SkipAudits) {
    $auditPerf = Join-Path $expansionRoot "skills\bp-il2cpp-performance\scripts\audit_cs_perf.py"
    if (Test-Path $auditPerf) {
        Write-Host "==> Running IL2CPP performance audit (audit_cs_perf.py)..."
        & python $auditPerf `
            (Join-Path $expansionRoot "Framework\src") `
            (Join-Path $expansionRoot "RoomFramework\src") `
            (Join-Path $expansionRoot "SigilExpansion\src")
        if ($LASTEXITCODE -ne 0) { throw "audit_cs_perf.py failed with exit code $LASTEXITCODE." }
    }

    $verifyContract = Join-Path $expansionRoot "tools\verify_room_contract.py"
    if (Test-Path $verifyContract) {
        Write-Host "==> Running room contract check (verify_room_contract.py)..."
        & python $verifyContract --no-check-deployed
        if ($LASTEXITCODE -ne 0) { throw "verify_room_contract.py failed with exit code $LASTEXITCODE." }
    }

    $auditCrossRefs = Join-Path $expansionRoot "tools\audit_cross_refs.py"
    if (Test-Path $auditCrossRefs) {
        Write-Host "==> Running cross-reference audit (audit_cross_refs.py)..."
        & python $auditCrossRefs
        if ($LASTEXITCODE -ne 0) { throw "audit_cross_refs.py failed with exit code $LASTEXITCODE." }
    }
}

# 2. Clean prior Release outputs so stale PDBs or DLLs cannot linger
foreach ($proj in $projects) {
    if (Test-Path $proj.OutDir) {
        Remove-Item -Recurse -Force $proj.OutDir
    }
}

# 3. Build all 3 projects in dependency order (Release, no debug symbols, no Mods/ deploy)
$builtDlls = @()
foreach ($proj in $projects) {
    if (-not (Test-Path $proj.Csproj)) {
        throw "Project file not found: '$($proj.Csproj)'."
    }

    $buildArgs = @(
        "build", $proj.Csproj,
        "-c", "Release",
        "-m:1",
        "-p:SkipDeploy=true",
        "-p:BuildProjectReferences=false",
        "-p:EnableSourceControlManagerQueries=false",
        "-p:IncludeSourceRevisionInInformationalVersion=false"
    )
    if ($NoRestore) {
        $buildArgs += "--no-restore"
    }
    if (-not [string]::IsNullOrWhiteSpace($GameDir)) {
        $buildArgs += "-p:GameDir=$GameDir"
    }
    if (-not [string]::IsNullOrWhiteSpace($resolvedQuickSaveDll)) {
        $buildArgs += "-p:QuickSaveDll=$resolvedQuickSaveDll"
    }

    Write-Host "==> Building $($proj.Name) (Release, no debug symbols)..."
    & dotnet @buildArgs
    if ($LASTEXITCODE -ne 0) { throw "Release build failed for $($proj.Name) with exit code $LASTEXITCODE." }

    $dllPath = Join-Path $proj.OutDir $proj.DllName
    if (-not (Test-Path $dllPath)) {
        throw "Expected Release DLL not found at '$dllPath'."
    }
    $builtDlls += @{ Name = $proj.DllName; Path = $dllPath; OutDir = $proj.OutDir }
}

# 4. Verify zero PDB files were emitted in any Release output directory
foreach ($item in $builtDlls) {
    $pdbs = @(Get-ChildItem -Path $item.OutDir -Filter "*.pdb" -Recurse)
    if ($pdbs.Count -gt 0) {
        $names = ($pdbs | ForEach-Object { $_.FullName }) -join ", "
        throw "Release output for $($item.Name) contains PDB file(s): $names"
    }
}

if (-not [string]::IsNullOrWhiteSpace($resolvedQuickSaveDll)) {
    $builtDlls += @{
        Name   = "YggBp-QuickSave.dll"
        Path   = $resolvedQuickSaveDll
        OutDir = (Split-Path -Parent $resolvedQuickSaveDll)
    }
}

# 5. Binary sanitization scan across all packaged Release DLLs
$forbiddenPatterns = @(
    "Users\",
    "Users/",
    ".pdb",
    "debug_captures",
    ".test_queue"
)
if (-not [string]::IsNullOrWhiteSpace($env:USERNAME) -and $env:USERNAME.Length -ge 2) {
    $forbiddenPatterns += "\$($env:USERNAME)\"
    $forbiddenPatterns += "/$($env:USERNAME)/"
}

$allLeaks = @()
foreach ($item in $builtDlls) {
    $rawBytes = [System.IO.File]::ReadAllBytes($item.Path)
    $asciiText = [System.Text.Encoding]::ASCII.GetString($rawBytes)
    $utf16Text = [System.Text.Encoding]::Unicode.GetString($rawBytes)

    $dllLeaks = @()
    foreach ($pat in $forbiddenPatterns) {
        if ($asciiText.IndexOf($pat, [System.StringComparison]::OrdinalIgnoreCase) -ge 0 -or
            $utf16Text.IndexOf($pat, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
            $dllLeaks += $pat
        }
    }
    if ($dllLeaks.Count -gt 0) {
        $allLeaks += "$($item.Name): [$($dllLeaks -join ', ')]"
    }
}

if ($allLeaks.Count -gt 0) {
    throw "Sanitization check FAILED! Release DLL(s) contain forbidden pattern(s): $($allLeaks -join '; ')"
}
Write-Host "==> Binary sanitization check PASSED across all $($builtDlls.Count) Release DLLs (no PDB, local user paths, or dev harness paths found)."

# 6. Build and verify Release .pak asset archives (into dist/release_paks/)
if (-not $SkipPaks) {
    $buildPaks = Join-Path $expansionRoot "tools\build_paks.py"
    if (-not (Test-Path $buildPaks)) {
        throw "build_paks.py not found at '$buildPaks'."
    }
    $pakArgs = @($buildPaks, "--alpha-release", "--out-dir", $paksDir, "--verify")
    if ($NoVideos) {
        $pakArgs += "--no-videos"
    }
    Write-Host "==> Building & verifying Release .pak asset archives (build_paks.py --alpha-release --out-dir $paksDir --verify$(if ($NoVideos) { ' --no-videos' }))..."
    & python @pakArgs
    if ($LASTEXITCODE -ne 0) { throw "build_paks.py --alpha-release --verify failed with exit code $LASTEXITCODE." }
}

$pakFiles = @()
foreach ($pakName in $expectedPaks) {
    $pakPath = Join-Path $paksDir $pakName
    if (-not (Test-Path $pakPath)) {
        throw "Required .pak archive not found: '$pakPath'."
    }
    $pakFiles += @{ Name = $pakName; Path = $pakPath }
}
Write-Host "==> Verified $($pakFiles.Count) .pak archive(s) in $paksDir."

# 7. Resolve release version from BluePrinceExpansion.csproj (unless overridden via -Version)
$expansionCsproj = ($projects | Where-Object { $_.Key -eq "expansion" }).Csproj
$versionsByProj = @{}
foreach ($proj in $projects) {
    [xml]$xml = Get-Content -Path $proj.Csproj
    $v = ($xml.Project.PropertyGroup.AssemblyVersion | Where-Object { $_ } | Select-Object -First 1)
    if ([string]::IsNullOrWhiteSpace($v)) { $v = "0.0.0" }
    $versionsByProj[$proj.Name] = $v
}
$distinctVersions = @($versionsByProj.Values | Select-Object -Unique)
if ($distinctVersions.Count -gt 1) {
    $pairs = ($versionsByProj.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join ", "
    Write-Warning "AssemblyVersion differs across projects: $pairs"
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    $rawVer = $versionsByProj["YggBp-CornersOfTheRealm"]
    $versionShort = ($rawVer -replace '(\.0)+$', '')
    if ($versionShort -notmatch '\.') { $versionShort = "$versionShort.0" }
} else {
    $versionShort = $Version.TrimStart('v', 'V')
}

# 9. Stage Release DLLs and package clean dist/CornersOfTheRealm-v<version>.zip (Mods/... root)
New-Item -ItemType Directory -Force -Path $distDir | Out-Null
New-Item -ItemType Directory -Force -Path $releaseDllsDir | Out-Null

# Copy the Release DLLs into dist/release/ for convenient inspection/deploy
foreach ($item in $builtDlls) {
    Copy-Item -Path $item.Path -Destination (Join-Path $releaseDllsDir $item.Name) -Force
}

$zipSuffix = if ($NoVideos) { "-novideos" } else { "" }
$zipPath = Join-Path $distDir "CornersOfTheRealm-v$versionShort$zipSuffix.zip"
if (Test-Path $zipPath) { Remove-Item -Force $zipPath }

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$zipEntries = New-Object System.Collections.Generic.List[object]
foreach ($item in $builtDlls) {
    $zipEntries.Add(@{
        EntryName = "Mods/$($item.Name)"
        Source    = $item.Path
        Level     = [System.IO.Compression.CompressionLevel]::Optimal
    })
}
foreach ($pak in $pakFiles) {
    $zipEntries.Add(@{
        EntryName = "Mods/CornersOfTheRealm/paks/$($pak.Name)"
        Source    = $pak.Path
        Level     = [System.IO.Compression.CompressionLevel]::NoCompression
    })
}

Write-Host "==> Packaging $zipPath ($($zipEntries.Count) files)..."
$zipStream = [System.IO.File]::Open($zipPath, [System.IO.FileMode]::Create)
try {
    $archive = New-Object System.IO.Compression.ZipArchive($zipStream, [System.IO.Compression.ZipArchiveMode]::Create, $false)
    try {
        foreach ($entry in $zipEntries) {
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $archive,
                $entry.Source,
                $entry.EntryName,
                $entry.Level
            ) | Out-Null
        }
    } finally {
        $archive.Dispose()
    }
} finally {
    $zipStream.Dispose()
}

$zipInfo = Get-Item -Path $zipPath
$zipHash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash
$zipSizeMb = [Math]::Round($zipInfo.Length / 1MB, 2)

Write-Host ""
Write-Host "==> Release archive manifest:"
foreach ($entry in $zipEntries) {
    $szMb = [Math]::Round((Get-Item -Path $entry.Source).Length / 1MB, 2)
    Write-Host ("    {0,-58} {1,8:N2} MB" -f $entry.EntryName, $szMb)
}
Write-Host ""
Write-Host "==> Release artifacts ready:"
Write-Host "    DLLs:   $releaseDllsDir"
Write-Host "    ZIP:    $zipPath ($zipSizeMb MB)"
Write-Host "    SHA256: $zipHash"
