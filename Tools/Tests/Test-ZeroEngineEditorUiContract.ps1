#Requires -Version 7.0
param(
    [string]$RepoRoot = (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent)
)

$ErrorActionPreference = 'Stop'

function Assert-Contract([bool]$Condition, [string]$Message) {
    if (-not $Condition) {
        throw "Editor UI contract failed: $Message"
    }
}

function Read-Json([string]$Path) {
    Assert-Contract (Test-Path -LiteralPath $Path) "Missing JSON: $Path"
    return Get-Content -Raw -LiteralPath $Path | ConvertFrom-Json
}

function Get-CSharpMethodBodies([string]$Source, [string]$MethodName) {
    $escapedName = [regex]::Escape($MethodName)
    $matches = [regex]::Matches(
        $Source,
        "(?m)^\s*(?:public|private|protected|internal)\s+(?:override\s+)?(?:static\s+)?void\s+$escapedName\s*\(")
    $bodies = @()

    foreach ($match in $matches) {
        $start = $Source.IndexOf('{', $match.Index + $match.Length)
        if ($start -lt 0) { continue }

        $depth = 0
        $inString = $false
        $inChar = $false
        $inLineComment = $false
        $inBlockComment = $false
        $verbatim = $false
        $escaped = $false

        for ($index = $start; $index -lt $Source.Length; $index++) {
            $char = $Source[$index]
            $next = if ($index + 1 -lt $Source.Length) { $Source[$index + 1] } else { [char]0 }

            if ($inLineComment) {
                if ($char -eq "`n") { $inLineComment = $false }
                continue
            }
            if ($inBlockComment) {
                if ($char -eq '*' -and $next -eq '/') {
                    $inBlockComment = $false
                    $index++
                }
                continue
            }
            if ($inString) {
                if ($verbatim -and $char -eq '"' -and $next -eq '"') {
                    $index++
                    continue
                }
                if (-not $verbatim -and $char -eq '\' -and -not $escaped) {
                    $escaped = $true
                    continue
                }
                if ($char -eq '"' -and -not $escaped) { $inString = $false }
                $escaped = $false
                continue
            }
            if ($inChar) {
                if ($char -eq '\' -and -not $escaped) {
                    $escaped = $true
                    continue
                }
                if ($char -eq "'" -and -not $escaped) { $inChar = $false }
                $escaped = $false
                continue
            }
            if ($char -eq '/' -and $next -eq '/') {
                $inLineComment = $true
                $index++
                continue
            }
            if ($char -eq '/' -and $next -eq '*') {
                $inBlockComment = $true
                $index++
                continue
            }
            if ($char -eq '"') {
                $inString = $true
                $verbatim = $index -gt 0 -and $Source[$index - 1] -eq '@'
                continue
            }
            if ($char -eq "'") {
                $inChar = $true
                continue
            }
            if ($char -eq '{') { $depth++ }
            if ($char -eq '}') {
                $depth--
                if ($depth -eq 0) {
                    $bodies += $Source.Substring($start, $index - $start + 1)
                    break
                }
            }
        }
    }

    return $bodies
}

# Source floors and the reviewed dependency pins have different meanings. A new
# patch is allowed within the same major; a changed dependency needs review.
$contract = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $PSScriptRoot 'EditorUiContract.json') | ConvertFrom-Json -AsHashtable
$editorUiId = 'com.zerogamestudio.zeroengine.editor-ui'
$editorUiRoot = Join-Path $RepoRoot 'com.zerogamestudio.zeroengine.editor-ui'
$editorUiPackage = Read-Json (Join-Path $editorUiRoot 'package.json')
Assert-Contract ($editorUiPackage.name -eq 'com.zerogamestudio.zeroengine.editor-ui') 'Unexpected editor-ui package name.'
$sourceVersion = [semver]$editorUiPackage.version
$minimum = [semver]$contract.editorUiMinimum
Assert-Contract ($sourceVersion -ge $minimum -and $sourceVersion.Major -eq $minimum.Major) "Unsupported editor-ui source version $sourceVersion."
Assert-Contract ($editorUiPackage.unity -eq '6000.6') 'editor-ui must target Unity 6000.6.'
Assert-Contract ($null -eq $editorUiPackage.dependencies -or @($editorUiPackage.dependencies.psobject.Properties).Count -eq 0) 'editor-ui production package must not declare dependencies.'

$editorUiAsmdef = Read-Json (Join-Path $editorUiRoot 'Editor/ZeroEngine.EditorUI.Editor.asmdef')
Assert-Contract ($editorUiAsmdef.name -eq 'ZeroEngine.EditorUI.Editor') 'Unexpected editor-ui assembly name.'
Assert-Contract ($editorUiAsmdef.autoReferenced -eq $false) 'editor-ui assembly must set autoReferenced=false.'
Assert-Contract ($editorUiAsmdef.includePlatforms.Count -eq 1 -and $editorUiAsmdef.includePlatforms[0] -eq 'Editor') 'editor-ui assembly must be Editor-only.'

$productionSources = Get-ChildItem -LiteralPath (Join-Path $editorUiRoot 'Editor') -Filter '*.cs' -File -Recurse
$forbiddenProductionTokens = 'UnityEditor\.PackageManager|System\.Net|HttpClient|WebRequest|TypeCache|System\.Reflection|\b(?:File|Directory|FileStream|FileInfo|DirectoryInfo|StreamReader|StreamWriter)\s*\.'
foreach ($sourceFile in $productionSources) {
    $source = Get-Content -Raw -Encoding UTF8 -LiteralPath $sourceFile.FullName
    $relative = [IO.Path]::GetRelativePath($editorUiRoot, $sourceFile.FullName).Replace('\', '/')
    Assert-Contract (-not [regex]::IsMatch($source, $forbiddenProductionTokens)) "Forbidden production dependency in $relative."
    # Toolkit's theme resolves bundled style sheets. Do not grant general asset
    # access or file IO to the gallery, the theme, or the other controls.
    $isTheme = $relative -ceq 'Editor/Toolkit/ZeTheme.cs'
    if ($isTheme) {
        $source = $source.Replace('using System.IO;', '')
        $source = $source -creplace 'AssetDatabase\.(?:LoadAssetAtPath<StyleSheet>|FindAssets|GUIDToAssetPath)\(', ''
        foreach ($sheet in 'ZeTokens', 'ZeLayout', 'ZeControls') {
            $asset = "Editor/Toolkit/Styles/$sheet.uss"
            Assert-Contract ($source.Contains($asset) -and (Test-Path -LiteralPath (Join-Path $editorUiRoot $asset))) "Missing theme style sheet $asset"
        }
    } else {
        Assert-Contract (-not [regex]::IsMatch($source, 'StyleSheet|\.uss\b')) "Style loading outside ZeTheme in $relative."
    }
    if ($relative -ceq 'Editor/Toolkit/ZeDesignSystemGalleryWindow.cs') {
        $source = $source.Replace('[MenuItem("Tools/ZeroEngine/Editor UI/Design System Gallery", false, 900)]', '')
    }
    Assert-Contract (-not [regex]::IsMatch($source, 'AssetDatabase|System\.IO|MenuItem')) "Forbidden editor side effect in $relative."
    if ($relative -cne 'Editor/EditorUiPalette.cs' -and -not $isTheme) {
        Assert-Contract (-not [regex]::IsMatch($source, '\b(?:new\s+)?Color(?:32)?\s*\(|\bColor(?:32)?\.')) "Color literal outside the two palettes in $relative."
    }
}
$tokensSource = Get-Content -Raw -LiteralPath (Join-Path $editorUiRoot 'Editor/EditorUiTokens.cs')
Assert-Contract (-not [regex]::IsMatch($tokensSource, '\bColor(?:32)?\b')) 'EditorUiTokens.cs must contain sizes only.'

$referencingAssemblies = @{}
foreach ($packageDir in Get-ChildItem -LiteralPath $RepoRoot -Directory -Filter 'com.zerogamestudio.*') {
    $name = $packageDir.Name
    $manifest = Read-Json (Join-Path $packageDir.FullName 'package.json')
    $editor = Join-Path $packageDir.FullName 'Editor'
    $refs = @()
    if (Test-Path -LiteralPath $editor) {
        foreach ($path in Get-ChildItem -LiteralPath $editor -Recurse -File -Filter '*.asmdef') {
            $asm = Read-Json $path.FullName
            if ($asm.references -cnotcontains 'ZeroEngine.EditorUI.Editor') { continue }
            Assert-Contract ($asm.includePlatforms.Count -eq 1 -and $asm.includePlatforms[0] -ceq 'Editor') "$($asm.name) must be Editor-only."
            $refs += $asm.name
        }
    }
    $dep = $manifest.dependencies.$editorUiId
    if ($refs.Count -eq 0 -and !$dep -and !$contract.consumers.Contains($name)) { continue }
    $expected = $contract.consumers[$name]
    Assert-Contract ($null -ne $expected -and $name -ceq $manifest.name) "Unregistered editor-ui consumer $name."
    $floor = [semver]$expected.minimum
    $version = [semver]$manifest.version
    Assert-Contract ($version -ge $floor -and $version.Major -eq $floor.Major) "Unsupported source version for $name."
    Assert-Contract ($dep -ceq $expected.editorUi -and [semver]$dep -le $sourceVersion) "Unexpected editor-ui dependency for $name."
    Assert-Contract (-not (Compare-Object @($expected.assemblies) $refs -CaseSensitive)) "Editor assembly references differ for $name."
    $referencingAssemblies[$name] = $refs
}
Assert-Contract (-not (Compare-Object @($contract.consumers.Keys) @($referencingAssemblies.Keys) -CaseSensitive)) 'Missing editor-ui consumer package.'

$projectAtlasPanelSource = Get-Content -Raw -LiteralPath (
    Join-Path $RepoRoot 'com.zerogamestudio.zeroengine.project-tools/Editor/ProjectAtlas/ProjectAtlasWorkspacePanel.cs')
Assert-Contract (
    [regex]::IsMatch($projectAtlasPanelSource, '(?s)DrawFeatureButtons.*?EditorUiGUILayout\.SelectionButton')) `
    'Project Atlas feature rows must use the standard centered selection button.'
Assert-Contract (-not $projectAtlasPanelSource.Contains('DrawFeatureRow')) `
    'Project Atlas feature buttons must not regress to split overlay labels.'
Assert-Contract (-not $projectAtlasPanelSource.Contains('GUIStyle.none')) `
    'Project Atlas feature rows must not regress to invisible click targets.'

$legacyPackage = Read-Json (Join-Path $RepoRoot 'com.zerogamestudio.zeroengine/package.json')
Assert-Contract ($null -eq $legacyPackage.dependencies.'com.zerogamestudio.zeroengine.dashboard') 'Legacy ZeroEngine must not depend on Dashboard.'

$coveragePath = Join-Path $editorUiRoot 'Editor/EditorUiWindowCoverage.json'
$fixturePath = Join-Path $editorUiRoot 'Tests/Editor/Fixtures/EditorUiWindowCoverage.json'
Assert-Contract ((Get-FileHash -ErrorAction Stop -LiteralPath $coveragePath).Hash -ceq (Get-FileHash -ErrorAction Stop -LiteralPath $fixturePath).Hash) 'Production and fixture coverage bytes differ.'
$coverage = Read-Json $coveragePath
Assert-Contract ($coverage.schemaVersion -eq 1) 'Coverage schemaVersion must be 1.'
$routeCount = $contract.windowRoutes
$targetCount = $routeCount + $contract.hostTargets.Count
$typeCount = $targetCount - $contract.sharedWindowRoutes.Count
Assert-Contract ($coverage.records.Count -eq $targetCount) "Coverage must contain $targetCount records."
Assert-Contract (($coverage.records | Where-Object countsTowardModuleTotal).Count -eq $routeCount) 'Unexpected ordinary module count.'
Assert-Contract (($coverage.records.targetId | Sort-Object -Unique).Count -eq $targetCount) 'Coverage targetId values must be unique.'
Assert-Contract (($coverage.records.typeName | Sort-Object -Unique).Count -eq $typeCount) 'Unexpected coverage type count.'
$hosts = @($coverage.records | Where-Object { !$_.descriptorFullId } | ForEach-Object targetId)
Assert-Contract (-not (Compare-Object $contract.hostTargets $hosts -CaseSensitive)) 'Coverage host targets differ.'
$shared = @($coverage.records | Where-Object { !$_.countsTowardModuleTotal -and $_.descriptorFullId } | ForEach-Object targetId)
Assert-Contract (-not (Compare-Object $contract.sharedWindowRoutes $shared -CaseSensitive)) 'Shared window aliases differ.'

$descriptorIds = @()
foreach ($packageDirectory in Get-ChildItem -LiteralPath $RepoRoot -Directory -Filter 'com.zerogamestudio.*') {
    $descriptorPath = Join-Path $packageDirectory.FullName 'Editor/ZeroEngineDashboardModule.json'
    if (-not (Test-Path -LiteralPath $descriptorPath)) { continue }
    $descriptor = Read-Json $descriptorPath
    foreach ($entry in $descriptor.entries) {
        if ($entry.kind -eq 'window') {
            $descriptorIds += "$($descriptor.moduleId)/$($entry.id)"
        }
    }
}
$coverageDescriptorIds = @($coverage.records | Where-Object { $null -ne $_.descriptorFullId } | ForEach-Object descriptorFullId)
Assert-Contract ($descriptorIds.Count -eq $routeCount) "Production descriptors must expose exactly $routeCount window routes."
Assert-Contract ($coverageDescriptorIds.Count -eq $routeCount) "Coverage must bind exactly $routeCount descriptor routes."
Assert-Contract (-not (Compare-Object $descriptorIds $coverageDescriptorIds -CaseSensitive)) 'Coverage descriptor IDs must equal the production window descriptor set.'

foreach ($record in $coverage.records) {
    Assert-Contract ($record.migrationStatus -eq 'migrated') "$($record.targetId) is not migrated."
    Assert-Contract (@('imgui', 'ui-toolkit', 'conditional-odin') -contains $record.technology) "$($record.targetId) has an invalid technology."
    if ($record.descriptorFullId) {
        Assert-Contract ($record.descriptorFullId -ceq $record.targetId) "Coverage route mismatch for $($record.targetId)."
    }
    $sourcePath = Join-Path $RepoRoot $record.sourcePath
    Assert-Contract (Test-Path -LiteralPath $sourcePath) "$($record.targetId) source is missing."
    $source = Get-Content -Raw -LiteralPath $sourcePath
    $simpleTypeName = ($record.typeName -split '\.')[-1]
    Assert-Contract ([regex]::IsMatch($source, "\bclass\s+$([regex]::Escape($simpleTypeName))\b")) "$($record.targetId) type marker is missing."
    Assert-Contract ($source.Contains('EditorUiSurface')) "$($record.targetId) lacks EditorUiSurface."

    if ($record.targetId -ceq 'dashboard-shell') {
        $hostView = Join-Path (Split-Path -Parent $sourcePath) 'ZeroEngineDashboard.HostView.cs'
        $source += Get-Content -LiteralPath $hostView -Raw -Encoding UTF8
    }

    $methodNames = @($record.integrationMethod -split '\s*/\s*')
    $allBodies = @()
    foreach ($methodName in $methodNames) {
        $bodies = @(Get-CSharpMethodBodies $source $methodName)
        Assert-Contract ($bodies.Count -gt 0) "$($record.targetId) is missing $methodName."
        $allBodies += $bodies
    }
    $joinedBodies = $allBodies -join "`n"
    Assert-Contract ([regex]::IsMatch($joinedBodies, 'EditorUiGUILayout|EditorUiElements|EditorUiStyles|new\s+ZeWindowShell\s*\(')) "$($record.targetId) integration method lacks a shared UI marker."
    Assert-Contract (-not [regex]::IsMatch($joinedBodies, '\b(?:new\s+)?Color(?:32)?\s*\(|\bColor(?:32)?\.')) "$($record.targetId) integration method contains an unapproved color token."
    Assert-Contract (-not [regex]::IsMatch($joinedBodies, 'new\s+GUIStyle\s*\(')) "$($record.targetId) integration method contains a top-level GUIStyle."

    foreach ($exception in @($record.exceptions)) {
        Assert-Contract (@('Color', 'Color32', 'GUIStyle') -contains $exception.token) "$($record.targetId) has an invalid exception token."
        Assert-Contract (@('domain-canvas', 'domain-chart') -contains $exception.scope) "$($record.targetId) has an invalid exception scope."
        Assert-Contract ($methodNames -notcontains $exception.method) "$($record.targetId) cannot exempt its integration method."
        Assert-Contract (-not [string]::IsNullOrWhiteSpace($exception.reason)) "$($record.targetId) exception needs a reason."
        $exceptionBodies = @(Get-CSharpMethodBodies $source $exception.method)
        Assert-Contract ($exceptionBodies.Count -gt 0) "$($record.targetId) exception method is missing."
        Assert-Contract (-not [regex]::IsMatch(($exceptionBodies -join "`n"), 'EditorUiGUILayout|EditorUiElements|Header|Card|Status')) "$($record.targetId) cannot exempt shared chrome."
    }
}

$globalSearch = Get-Content -Raw -LiteralPath (Join-Path $RepoRoot 'com.zerogamestudio.zeroengine/Editor/GlobalSearchWindow.cs')
Assert-Contract (-not [regex]::IsMatch($globalSearch, 'ODIN_INSPECTOR|Sirenix|OdinEditorWindow')) 'GlobalSearchWindow must have one built-in implementation.'

Write-Host "PASS Editor UI descriptors=$routeCount coverage=$targetCount types=$typeCount"
