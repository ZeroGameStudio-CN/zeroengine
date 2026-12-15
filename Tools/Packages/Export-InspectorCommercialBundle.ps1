#Requires -Version 7.0
<#
.SYNOPSIS
    Exports the standalone ZeroEngine Inspector commercial bundle (editor-ui + preview + inspector)
    into a drop-in Unity Assets folder (e.g. Assets/ZeroEngine/Inspector) and runs Asset Store
    compliance checks.
.DESCRIPTION
    Packages all production Editor/Runtime code, styles, samples (Samples~ -> Samples),
    bilingual documentation (Documentation~ -> Documentation), licenses, and deterministic .meta
    files while stripping internal Tests/ and dev-only metadata. Runs strict compliance assertions
    covering .meta completeness, forbidden network/telemetry calls, hardcoded paths, third-party
    Odin isolation, and valid unique .asmdef definitions.
#>
[CmdletBinding()]
param(
    [string]$RootPath = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path,
    [Parameter(Mandatory = $true)]
    [string]$OutputDir,
    [switch]$Force,
    [switch]$IncludeTests
)

$ErrorActionPreference = 'Stop'

function Assert-Condition {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) {
        throw "Compliance audit failed: $Message"
    }
}

function Copy-FilteredTree {
    param(
        [string]$Source,
        [string]$Destination,
        [string[]]$ExcludeDirNames = @('Tests', '.git', 'node_modules')
    )

    if (-not (Test-Path -LiteralPath $Source)) { return }
    New-Item -ItemType Directory -Force -Path $Destination | Out-Null

    foreach ($item in Get-ChildItem -LiteralPath $Source -Force) {
        if ($item.PSIsContainer) {
            if ($ExcludeDirNames -contains $item.Name) { continue }
            $childDest = Join-Path $Destination $item.Name
            Copy-FilteredTree -Source $item.FullName -Destination $childDest -ExcludeDirNames $ExcludeDirNames
            $metaSrc = $item.FullName + '.meta'
            if (Test-Path -LiteralPath $metaSrc) {
                Copy-Item -LiteralPath $metaSrc -Destination ($childDest + '.meta') -Force
            }
        } else {
            if ($item.Name -match '\.meta$') {
                $baseName = $item.Name.Substring(0, $item.Name.Length - 5)
                if ($ExcludeDirNames -contains $baseName) { continue }
            }
            Copy-Item -LiteralPath $item.FullName -Destination (Join-Path $Destination $item.Name) -Force
        }
    }
}

$resolvedRoot = (Resolve-Path -LiteralPath $RootPath).Path
$pkgEditorUi = Join-Path $resolvedRoot 'com.zerogamestudio.zeroengine.editor-ui'
$pkgPreview = Join-Path $resolvedRoot 'com.zerogamestudio.zeroengine.preview'
$pkgInspector = Join-Path $resolvedRoot 'com.zerogamestudio.zeroengine.inspector'

foreach ($pkg in @($pkgEditorUi, $pkgPreview, $pkgInspector)) {
    Assert-Condition (Test-Path -LiteralPath (Join-Path $pkg 'package.json')) "Missing package root: $pkg"
}

$resolvedOut = [System.IO.Path]::GetFullPath($OutputDir)
Assert-Condition (-not $resolvedOut.StartsWith($resolvedRoot, [StringComparison]::OrdinalIgnoreCase)) "OutputDir must be outside the repository root: $resolvedOut"

if (Test-Path -LiteralPath $resolvedOut) {
    if (-not $Force) {
        throw "OutputDir already exists (pass -Force to replace): $resolvedOut"
    }
    Remove-Item -LiteralPath $resolvedOut -Recurse -Force
}

$bundleRoot = Join-Path $resolvedOut 'Assets\ZeroEngine\Inspector'
New-Item -ItemType Directory -Force -Path $bundleRoot | Out-Null

$excludeDirs = if ($IncludeTests) { @('.git', 'node_modules') } else { @('Tests', '.git', 'node_modules') }

# 1. Copy production modules into clean single-root commercial layout
Copy-FilteredTree -Source (Join-Path $pkgEditorUi 'Editor') -Destination (Join-Path $bundleRoot 'EditorUI\Editor') -ExcludeDirNames $excludeDirs
Copy-FilteredTree -Source (Join-Path $pkgPreview 'Runtime') -Destination (Join-Path $bundleRoot 'Preview\Runtime') -ExcludeDirNames $excludeDirs
Copy-FilteredTree -Source (Join-Path $pkgPreview 'Editor') -Destination (Join-Path $bundleRoot 'Preview\Editor') -ExcludeDirNames $excludeDirs
Copy-FilteredTree -Source (Join-Path $pkgInspector 'Editor') -Destination (Join-Path $bundleRoot 'Inspector\Editor') -ExcludeDirNames $excludeDirs

# 2. Copy Samples~ -> Samples and Documentation~ -> Documentation
Copy-FilteredTree -Source (Join-Path $pkgInspector 'Samples~') -Destination (Join-Path $bundleRoot 'Samples') -ExcludeDirNames $excludeDirs
Copy-FilteredTree -Source (Join-Path $pkgInspector 'Documentation~') -Destination (Join-Path $bundleRoot 'Documentation') -ExcludeDirNames $excludeDirs

# 3. Copy root documentation & license files
foreach ($rootFile in @('README.md', 'CHANGELOG.md', 'LICENSE.md', 'Third Party Notices.txt')) {
    $srcFile = Join-Path $pkgInspector $rootFile
    if (Test-Path -LiteralPath $srcFile) {
        Copy-Item -LiteralPath $srcFile -Destination (Join-Path $bundleRoot $rootFile) -Force
    }
}

# Optionally include Tests when validating full suite in standalone Assets mode
if ($IncludeTests) {
    Copy-FilteredTree -Source (Join-Path $pkgEditorUi 'Tests') -Destination (Join-Path $bundleRoot 'EditorUI\Tests') -ExcludeDirNames @('.git')
    Copy-FilteredTree -Source (Join-Path $pkgPreview 'Tests') -Destination (Join-Path $bundleRoot 'Preview\Tests') -ExcludeDirNames @('.git')
    Copy-FilteredTree -Source (Join-Path $pkgInspector 'Tests') -Destination (Join-Path $bundleRoot 'Inspector\Tests') -ExcludeDirNames @('.git')
}

# 4. Run Asset Store Compliance Audit on exported bundle
$allFiles = @(Get-ChildItem -LiteralPath $bundleRoot -Recurse -File)
$codeFiles = @($allFiles | Where-Object { $_.Extension -in @('.cs', '.uss', '.asmdef', '.asset', '.prefab') })
$csFiles = @($allFiles | Where-Object { $_.Extension -eq '.cs' })
$asmdefFiles = @($allFiles | Where-Object { $_.Extension -eq '.asmdef' })

# 4a. Every code/asset/asmdef file must have a matching .meta (except optional generated files)
$missingMetas = @()
foreach ($file in $codeFiles) {
    if (-not (Test-Path -LiteralPath ($file.FullName + '.meta'))) {
        $missingMetas += $file.FullName.Substring($bundleRoot.Length + 1)
    }
}
Assert-Condition ($missingMetas.Count -eq 0) ("Missing .meta files: " + ($missingMetas -join ', '))

# 4b. Unique & valid .asmdef names + no duplicate GUIDs across .meta files
$asmNames = @{}
foreach ($asm in $asmdefFiles) {
    $json = Get-Content -LiteralPath $asm.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
    Assert-Condition (-not [string]::IsNullOrWhiteSpace($json.name)) "Blank asmdef name: $($asm.FullName)"
    Assert-Condition (-not $asmNames.ContainsKey($json.name)) "Duplicate asmdef name: $($json.name)"
    $asmNames[$json.name] = $asm.FullName
}

$guidMap = @{}
foreach ($meta in ($allFiles | Where-Object { $_.Extension -eq '.meta' })) {
    $text = Get-Content -LiteralPath $meta.FullName -Raw -Encoding UTF8
    if ($text -match '(?m)^guid:\s*([0-9a-fA-F]{32})\s*$') {
        $g = $Matches[1].ToLowerInvariant()
        Assert-Condition (-not $guidMap.ContainsKey($g)) "Duplicate GUID '$g' in $($meta.FullName) and $($guidMap[$g])"
        $guidMap[$g] = $meta.FullName
    }
}

# 4c. Forbidden network/telemetry & hardcoded path scans across production C# & docs
$forbiddenCodeTokens = @('UnityWebRequest', 'System.Net.Http', 'WebClient', 'HttpClient')
$hardcodedPathPattern = '(?i)\b[cd]:[/\\](users|projects|unity|temp)[/\\]'

foreach ($cs in $csFiles) {
    $rel = $cs.FullName.Substring($bundleRoot.Length + 1).Replace('\', '/')
    $isTest = $rel -match '/Tests/'
    $content = Get-Content -LiteralPath $cs.FullName -Raw -Encoding UTF8

    foreach ($token in $forbiddenCodeTokens) {
        Assert-Condition (-not $content.Contains($token)) "Forbidden network/telemetry token '$token' in $rel"
    }
    if (-not $isTest) {
        Assert-Condition ($content -notmatch $hardcodedPathPattern) "Hardcoded local machine path found in $rel"
        $isOdinBridge = $rel -match '/Odin/'
        if (-not $isOdinBridge) {
            Assert-Condition ($content -notmatch '\busing\s+Sirenix\b') "Hard Sirenix/Odin dependency outside Editor/Odin in $rel"
        }
    }
}

foreach ($doc in ($allFiles | Where-Object { $_.Extension -eq '.md' })) {
    $rel = $doc.FullName.Substring($bundleRoot.Length + 1).Replace('\', '/')
    $content = Get-Content -LiteralPath $doc.FullName -Raw -Encoding UTF8
    Assert-Condition ($content -notmatch $hardcodedPathPattern) "Hardcoded local machine path found in doc $rel"
}

# 4d. Ensure no Tests/ leaked into default commercial export
if (-not $IncludeTests) {
    $leakedTests = @($allFiles | Where-Object { $_.FullName -match '[\\/]Tests[\\/]' })
    Assert-Condition ($leakedTests.Count -eq 0) "Internal Tests/ leaked into commercial bundle"
}

# 5. Emit deterministic bundle-manifest.json outside Assets/
$versions = @{}
foreach ($pair in @(
    @('editor-ui', $pkgEditorUi),
    @('preview', $pkgPreview),
    @('inspector', $pkgInspector)
)) {
    $pjson = Get-Content -LiteralPath (Join-Path $pair[1] 'package.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $versions[$pjson.name] = $pjson.version
}

$inventory = @(
    $allFiles | Sort-Object FullName | ForEach-Object {
        $rel = $_.FullName.Substring($resolvedOut.Length + 1).Replace('\', '/')
        [ordered]@{
            path   = $rel
            bytes  = $_.Length
            sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    }
)

$manifest = [ordered]@{
    schemaVersion = 1
    product       = 'ZeroEngine Inspector Commercial Bundle'
    packages      = $versions
    includeTests  = [bool]$IncludeTests
    fileCount     = $inventory.Count
    asmdefs       = @($asmNames.Keys | Sort-Object)
    compliance    = [ordered]@{
        missingMetas     = 0
        duplicateGuids   = 0
        forbiddenTokens  = 0
        odinIsolated     = $true
        testsStripped    = (-not [bool]$IncludeTests)
    }
    files         = $inventory
}

$manifestPath = Join-Path $resolvedOut 'bundle-manifest.json'
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath -Encoding UTF8

Write-Output ([ordered]@{
    status        = 'PASS'
    bundleRoot    = $bundleRoot
    manifestPath  = $manifestPath
    fileCount     = $inventory.Count
    asmdefCount   = $asmNames.Count
    packages      = $versions
} | ConvertTo-Json -Compress)
