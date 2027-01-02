#Requires -Version 5.1
<#
.SYNOPSIS
    Universal Release packager for xCONFLiCTiONx public repositories.

.DESCRIPTION
    Auto-detects Windows, Android, Chrome Extension, VS Code Extension (.vsix), Web,
    Unity, Godot, and Bundle (scripts/server/vault/filters) targets in the repository,
    optionally unifies/bumps versions, builds Release packages into .\dist,
    generates SHA256SUMS.txt + RELEASE_NOTES.md, and optionally commits/pushes version bumps
    and creates or updates a GitHub Release via `gh`.
#>
[CmdletBinding()]
param(
    [string]$Version = "",
    [string]$OutputDir = "",
    [string]$Tag = "",
    [string]$Repo = "",
    [ValidateSet("All", "Windows", "Android", "Chrome", "VSCode", "Web", "Unity", "Godot", "Bundle")]
    [string[]]$Only = @("All"),
    [switch]$SkipBuild,
    [switch]$RebuildNative,
    [switch]$PackCrx,
    [switch]$Upload,
    [Alias("Push")]
    [switch]$CommitAndPush,
    [Alias("Clobber")]
    [switch]$Overwrite,
    [switch]$Draft,
    [switch]$Prerelease,
    [string]$DiscussionCategory = "",
    [switch]$NoDiscussion,
    [switch]$Yes,
    [switch]$NoPrompt,
    [Alias("h")]
    [switch]$Help,
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$ExtraArgs
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

# Support GNU-style flags like --help, --overwrite, --upload, --commit-and-push
if ($ExtraArgs) {
    foreach ($arg in $ExtraArgs) {
        switch -Regex ($arg) {
            '^--(help|h)$'                      { $Help = $true }
            '^--(overwrite|clobber)$'           { $Overwrite = $true }
            '^--upload$'                        { $Upload = $true }
            '^--(commit|push|commit-and-push)$' { $CommitAndPush = $true }
            '^--draft$'                         { $Draft = $true }
            '^--prerelease$'                    { $Prerelease = $true }
            '^--no-?discussion$'                { $NoDiscussion = $true }
            '^--skip-?build$'                   { $SkipBuild = $true }
            '^--rebuild-?native$'               { $RebuildNative = $true }
            '^--pack-?crx$'                     { $PackCrx = $true }
            '^--yes$'                           { $Yes = $true }
            '^--no-?prompt$'                    { $NoPrompt = $true }
            default { throw "Unknown argument: '$arg'. Run .\.package.ps1 -Help for usage." }
        }
    }
}

if ($Help) {
    Write-Host @'
Usage: .\.package.ps1 [options]
  Package Release builds into .\dist and optionally commit, push, & upload to GitHub.

  -Version <x.y.z>    Bump/unify component versions before building
  -Only <targets>     All (default), Windows, Android, Chrome, VSCode, Web, Unity, Godot, Bundle
  -SkipBuild          Package existing Release builds without recompiling/validating
  -RebuildNative      Rebuild native libs before building (if supported)
  -PackCrx            Also pack .crx for Chrome extensions
  -CommitAndPush      Commit version files & push HEAD (-Push, --push)
  -Upload             Create or update GitHub Release via gh
  -Overwrite          Replace existing release assets (--overwrite)
  -Draft              Create GitHub Release as draft
  -Prerelease         Mark GitHub Release as prerelease
  -DiscussionCategory <name>  Discussion category (default: Announcements/General)
  -NoDiscussion       Skip creating a GitHub Discussion for this release
  -Tag <tag>          Override GitHub Release tag (default: version)
  -Repo <owner/name>  Override GitHub repo
  -OutputDir <dir>    Staging directory (default: .\dist)
  -Yes / -NoPrompt    Skip confirmation / interactive prompts
  -Help               Show this help
'@
    return
}

if ($Host.Name -eq "ConsoleHost" -and -not $NoPrompt) {
    try { Clear-Host } catch {}
}

$RepoRoot = $PSScriptRoot
$RepoName = Split-Path -Leaf $RepoRoot
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $RepoRoot "dist"
}

$Utf8NoBom = [System.Text.UTF8Encoding]::new($false)

function Write-Step { param([string]$Message) Write-Host "`n==> $Message" -ForegroundColor Cyan }
function Write-Ok   { param([string]$Message) Write-Host "[OK] $Message" -ForegroundColor Green }
function Write-Warn { param([string]$Message) Write-Host "[WARN] $Message" -ForegroundColor Yellow }

function Get-Prop {
    param($Obj, [string]$Name)
    if ($null -ne $Obj -and $Obj.PSObject -and $Obj.PSObject.Properties[$Name]) {
        return $Obj.$Name
    }
    return $null
}

function Write-Utf8File {
    param([string]$Path, [string]$Content)
    $parent = Split-Path -Parent $Path
    if ($parent -and -not (Test-Path $parent)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }
    [System.IO.File]::WriteAllText($Path, $Content, $Utf8NoBom)
}

function Get-RepoRelativePath {
    param([string]$FullPath)
    $rootNorm = $RepoRoot.TrimEnd('\', '/')
    $fullNorm = (Resolve-Path $FullPath).Path
    if ($fullNorm.StartsWith($rootNorm, [System.StringComparison]::OrdinalIgnoreCase)) {
        return ($fullNorm.Substring($rootNorm.Length).TrimStart('\', '/') -replace '\\', '/')
    }
    return ($FullPath -replace '\\', '/')
}

function Invoke-QuietNative {
    param([scriptblock]$ScriptBlock)
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        & $ScriptBlock 2>$null
    }
    finally {
        $ErrorActionPreference = $prevEap
    }
}

function Get-LatestGitNumericVersion {
    if (-not (Get-Command git -ErrorAction SilentlyContinue)) { return $null }
    $tags = @(Invoke-QuietNative { & git -C $RepoRoot tag --list --sort=-v:refname })
    $ok = ($LASTEXITCODE -eq 0 -and $tags.Count -gt 0)
    $global:LASTEXITCODE = 0
    if ($ok) {
        foreach ($t in $tags) {
            $clean = "$t".Trim().TrimStart('v', 'V')
            if ($clean -match '^\d+(\.\d+){1,3}$') { return $clean }
        }
    }
    return $null
}

function Discover-RepoTargets {
    $targets = [PSCustomObject]@{
        Windows   = New-Object System.Collections.Generic.List[object]
        Android   = New-Object System.Collections.Generic.List[object]
        Chrome    = New-Object System.Collections.Generic.List[object]
        VSCode    = New-Object System.Collections.Generic.List[object]
        Web       = New-Object System.Collections.Generic.List[object]
        Unity     = New-Object System.Collections.Generic.List[object]
        Godot     = New-Object System.Collections.Generic.List[object]
        Bundle    = New-Object System.Collections.Generic.List[object]
        AuxFiles  = New-Object System.Collections.Generic.List[object]
    }

    $skipSubdirs = @(".git", ".idea", ".vs", ".vscode", "node_modules", "dist", "build", "artifacts", "Backups", "bin", "obj", "tools", "docs", "assets", "assets-src", "tests", "Library", "Temp", "Logs", "UserSettings", "Builds")
    $candidateDirs = New-Object System.Collections.Generic.List[string]
    $candidateDirs.Add($RepoRoot)
    Get-ChildItem -Path $RepoRoot -Directory -Force -ErrorAction SilentlyContinue |
        Where-Object { $skipSubdirs -notcontains $_.Name -and -not $_.Name.StartsWith(".") } |
        Sort-Object Name |
        ForEach-Object { $candidateDirs.Add($_.FullName) }

    foreach ($dir in $candidateDirs) {
        # 1. Windows target (has .build-Installer.ps1 or .build-installer.ps1)
        $installerScript = Get-ChildItem -Path $dir -File -Force -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -ieq ".build-Installer.ps1" -or $_.Name -ieq ".build-installer.ps1" } |
            Select-Object -First 1
        if ($installerScript) {
            $buildScript = Join-Path $dir ".build.ps1"
            $csprojFiles = @(Get-ChildItem -Path $dir -Filter "*.csproj" -Recurse -Depth 3 -ErrorAction SilentlyContinue |
                Where-Object { $_.FullName -notlike "*\Tests\*" -and $_.FullName -notlike "*\.Tests\*" -and (Get-Content $_.FullName -Raw) -match '<Version>' })
            $cmakeFile = Join-Path $dir "CMakeLists.txt"
            $instText = Get-Content $installerScript.FullName -Raw
            $installerBase = if ($instText -match '\$installerBase\s*=\s*"([^"]+)"') {
                $Matches[1]
            } elseif ($instText -match 'OutputBaseFilename=([^\r\n"]+)') {
                $Matches[1].Trim()
            } else {
                "$RepoName-Setup"
            }

            $targets.Windows.Add([PSCustomObject]@{
                Dir             = $dir
                BuildScript     = if (Test-Path $buildScript) { $buildScript } else { $null }
                InstallerScript = $installerScript.FullName
                InstallerBase   = $installerBase
                CsprojFiles     = $csprojFiles
                CMakeFile       = if (Test-Path $cmakeFile) { $cmakeFile } else { $null }
            })
        }

        # 2. Android target (has app\build.gradle.kts or app\build.gradle)
        $gradleKts = Join-Path $dir "app\build.gradle.kts"
        $gradleGroovy = Join-Path $dir "app\build.gradle"
        $gradleFile = if (Test-Path $gradleKts) { $gradleKts } elseif (Test-Path $gradleGroovy) { $gradleGroovy } else { $null }
        if ($gradleFile) {
            $wearMods = New-Object System.Collections.Generic.List[object]
            foreach ($wm in @("wear", "wear-relay")) {
                foreach ($gf in @((Join-Path $dir "$wm\build.gradle.kts"), (Join-Path $dir "$wm\build.gradle"))) {
                    if (Test-Path $gf) {
                        $wearMods.Add([PSCustomObject]@{ Name = $wm; GradleFile = $gf })
                        break
                    }
                }
            }
            $targets.Android.Add([PSCustomObject]@{
                Dir         = $dir
                GradleFile  = $gradleFile
                WearModules = $wearMods
            })
        }

        # 3. Chrome Extension target (manifest.json containing manifest_version)
        $manifestPath = Join-Path $dir "manifest.json"
        if ((Test-Path $manifestPath) -and -not (Test-Path (Join-Path $dir "app\build.gradle.kts")) -and -not (Test-Path (Join-Path $dir "app\build.gradle"))) {
            try {
                $m = Get-Content $manifestPath -Raw | ConvertFrom-Json
                if ($null -ne (Get-Prop $m "manifest_version")) {
                    $targets.Chrome.Add([PSCustomObject]@{
                        Dir          = $dir
                        ManifestPath = $manifestPath
                    })
                }
            } catch {}
        }
    }

    # 4. Unity target (ProjectSettings\ProjectSettings.asset at repo root)
    $unitySettings = Join-Path $RepoRoot "ProjectSettings\ProjectSettings.asset"
    if (Test-Path $unitySettings) {
        $winBuild = Join-Path $RepoRoot ".build.ps1"
        $andBuild = Join-Path $RepoRoot ".build-android.ps1"
        $targets.Unity.Add([PSCustomObject]@{
            Dir                = $RepoRoot
            SettingsPath       = $unitySettings
            WinBuildScript     = if (Test-Path $winBuild) { $winBuild } else { $null }
            AndroidBuildScript = if (Test-Path $andBuild) { $andBuild } else { $null }
        })
    }

    # 5. Godot target (project.godot at repo root)
    $godotProject = Join-Path $RepoRoot "project.godot"
    if (Test-Path $godotProject) {
        $godotBuild = Join-Path $RepoRoot ".build.ps1"
        $exportPresets = Join-Path $RepoRoot "export_presets.cfg"
        $targets.Godot.Add([PSCustomObject]@{
            Dir           = $RepoRoot
            ProjectFile   = $godotProject
            BuildScript   = if (Test-Path $godotBuild) { $godotBuild } else { $null }
            ExportPresets = if (Test-Path $exportPresets) { $exportPresets } else { $null }
        })
    }

    # 6. Root VS Code Extension or Web Static target
    $rootPkgPath = Join-Path $RepoRoot "package.json"
    if (Test-Path $rootPkgPath) {
        try {
            $pkg = Get-Content $rootPkgPath -Raw | ConvertFrom-Json
            $engines = Get-Prop $pkg "engines"
            if ($null -ne (Get-Prop $engines "vscode")) {
                $targets.VSCode.Add([PSCustomObject]@{
                    Dir         = $RepoRoot
                    PackageJson = $rootPkgPath
                    PackageName = [string]$pkg.name
                })
            }
            elseif ((Test-Path (Join-Path $RepoRoot "index.html")) -and $targets.Chrome.Count -eq 0) {
                $pkgName = Get-Prop $pkg "name"
                $targets.Web.Add([PSCustomObject]@{
                    Dir         = $RepoRoot
                    PackageJson = $rootPkgPath
                    PackageName = if ($pkgName) { [string]$pkgName } else { $RepoName }
                })
            }
        } catch {}
    }

    # Track auxiliary version manifests in multi-component repos (e.g. xProjectFilms, xAssistant)
    if ($targets.VSCode.Count -eq 0 -and $targets.Web.Count -eq 0) {
        foreach ($relPkg in @("package.json", "video\package.json")) {
            $p = Join-Path $RepoRoot $relPkg
            if (Test-Path $p) {
                try {
                    $pj = Get-Content $p -Raw | ConvertFrom-Json
                    if ($null -ne (Get-Prop $pj "version")) {
                        $targets.AuxFiles.Add([PSCustomObject]@{ Kind = "PackageJson"; Path = $p; Label = ($relPkg -replace '\\', '/') })
                    }
                } catch {}
            }
        }
    }
    foreach ($relPy in @("pyproject.toml", "server\pyproject.toml", "analyzer\pyproject.toml")) {
        $p = Join-Path $RepoRoot $relPy
        if ((Test-Path $p) -and ((Get-Content $p -Raw) -match '(?m)^version\s*=\s*"([^"]+)"')) {
            $targets.AuxFiles.Add([PSCustomObject]@{ Kind = "PyProject"; Path = $p; Label = ($relPy -replace '\\', '/') })
        }
    }

    # 7. Fallback Bundle target (scripts, vaults, filter lists, servers, Node/Python services without installers)
    $specificCount = $targets.Windows.Count + $targets.Android.Count + $targets.Chrome.Count + $targets.VSCode.Count + $targets.Web.Count + $targets.Unity.Count + $targets.Godot.Count
    if ($specificCount -eq 0) {
        $hasContent = @(Get-ChildItem -Path $RepoRoot -Force -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -notin @(".git", ".package.ps1", "dist") }).Count -gt 0
        if ($hasContent) {
            $versionFile = Join-Path $RepoRoot "VERSION"
            $pkgJson = if (Test-Path $rootPkgPath) { $rootPkgPath } else { $null }
            $pyProj = Join-Path $RepoRoot "pyproject.toml"
            $targets.Bundle.Add([PSCustomObject]@{
                Dir         = $RepoRoot
                PackageJson = $pkgJson
                PyProject   = if (Test-Path $pyProj) { $pyProj } else { $null }
                VersionFile = $versionFile
            })
        }
    }

    return $targets
}

function Get-RepoVersionInfo {
    param([PSCustomObject]$Targets)

    $entries = New-Object System.Collections.Generic.List[object]
    $versionFiles = New-Object System.Collections.Generic.List[string]

    foreach ($w in $Targets.Windows) {
        foreach ($cs in $w.CsprojFiles) {
            $csText = Get-Content $cs.FullName -Raw
            if ($csText -match '<Version>([^<]+)</Version>') {
                $v = $Matches[1].Trim()
                $entries.Add([PSCustomObject]@{ Type = "Windows"; Label = $cs.Name; Version = $v; Extra = "" })
                $versionFiles.Add((Get-RepoRelativePath $cs.FullName))
            }
        }
        if ($w.CMakeFile) {
            $cmText = Get-Content $w.CMakeFile -Raw
            if ($cmText -match 'project\([^\)]*?\bVERSION\s+([0-9]+(?:\.[0-9]+){1,3})') {
                $v = $Matches[1].Trim()
                $entries.Add([PSCustomObject]@{ Type = "Windows"; Label = "CMakeLists.txt"; Version = $v; Extra = "" })
                $versionFiles.Add((Get-RepoRelativePath $w.CMakeFile))
            }
        }
        $instText = Get-Content $w.InstallerScript -Raw
        if ($instText -match '\[string\]\$Version\s*=\s*"([^"]+)"') {
            $v = $Matches[1].Trim()
            if ($v) {
                $entries.Add([PSCustomObject]@{ Type = "Windows"; Label = (Split-Path -Leaf $w.InstallerScript); Version = $v; Extra = "" })
                $versionFiles.Add((Get-RepoRelativePath $w.InstallerScript))
            }
        }
        elseif ($instText -match '\$version\s*=\s*"([^"]+)"') {
            $v = $Matches[1].Trim()
            if ($v) {
                $entries.Add([PSCustomObject]@{ Type = "Windows"; Label = (Split-Path -Leaf $w.InstallerScript); Version = $v; Extra = "" })
                $versionFiles.Add((Get-RepoRelativePath $w.InstallerScript))
            }
        }
    }

    foreach ($a in $Targets.Android) {
        $gText = Get-Content $a.GradleFile -Raw
        $vn = if ($gText -match 'versionName\s*=?\s*"([^"]+)"') { $Matches[1].Trim() } else { "1.0.0" }
        $vc = if ($gText -match 'versionCode\s*=?\s*(\d+)') { [int]$Matches[1] } else { 1 }
        $entries.Add([PSCustomObject]@{ Type = "Android"; Label = "Android"; Version = $vn; Extra = "versionCode $vc"; Code = $vc })
        $versionFiles.Add((Get-RepoRelativePath $a.GradleFile))

        foreach ($wm in $a.WearModules) {
            $wText = Get-Content $wm.GradleFile -Raw
            $wvn = if ($wText -match 'versionName\s*=?\s*"([^"]+)"') { $Matches[1].Trim() } else { $vn }
            $wvc = if ($wText -match 'versionCode\s*=?\s*(\d+)') { [int]$Matches[1] } else { 1 }
            $entries.Add([PSCustomObject]@{ Type = "AndroidWear"; Label = "Android ($($wm.Name))"; Version = $wvn; Extra = "versionCode $wvc"; Code = $wvc })
            $versionFiles.Add((Get-RepoRelativePath $wm.GradleFile))
        }
    }

    foreach ($u in $Targets.Unity) {
        $uText = Get-Content $u.SettingsPath -Raw
        $uv = if ($uText -match '(?m)^\s*bundleVersion:\s*(\S+)') { $Matches[1].Trim() } else { "1.0.0" }
        $uc = if ($uText -match '(?m)^\s*AndroidBundleVersionCode:\s*(\d+)') { [int]$Matches[1] } else { 1 }
        $extra = if ($u.AndroidBuildScript) { "versionCode $uc" } else { "" }
        $entries.Add([PSCustomObject]@{ Type = "Unity"; Label = "Unity"; Version = $uv; Extra = $extra; Code = $uc })
        $versionFiles.Add((Get-RepoRelativePath $u.SettingsPath))
    }

    foreach ($g in $Targets.Godot) {
        $gText = Get-Content $g.ProjectFile -Raw
        $gv = if ($gText -match '(?m)^config/version="([^"]+)"') {
            $Matches[1].Trim()
        } elseif (Test-Path (Join-Path $g.Dir "VERSION")) {
            (Get-Content (Join-Path $g.Dir "VERSION") -Raw).Trim()
        } else {
            $gitVer = Get-LatestGitNumericVersion
            if ($gitVer) { $gitVer } else { "1.0.0" }
        }
        $entries.Add([PSCustomObject]@{ Type = "Godot"; Label = "Godot"; Version = $gv; Extra = "" })
        if ($gText -match '(?m)^config/version=') {
            $versionFiles.Add((Get-RepoRelativePath $g.ProjectFile))
        } elseif (Test-Path (Join-Path $g.Dir "VERSION")) {
            $versionFiles.Add("VERSION")
        }
    }

    foreach ($c in $Targets.Chrome) {
        $m = Get-Content $c.ManifestPath -Raw | ConvertFrom-Json
        $cv = [string]$m.version
        $entries.Add([PSCustomObject]@{ Type = "Chrome"; Label = "Chrome Ext"; Version = $cv; Extra = "" })
        $versionFiles.Add((Get-RepoRelativePath $c.ManifestPath))
    }

    foreach ($vsc in $Targets.VSCode) {
        $p = Get-Content $vsc.PackageJson -Raw | ConvertFrom-Json
        $vv = [string]$p.version
        $entries.Add([PSCustomObject]@{ Type = "VSCode"; Label = "VS Code Ext"; Version = $vv; Extra = "" })
        $versionFiles.Add((Get-RepoRelativePath $vsc.PackageJson))
    }

    foreach ($web in $Targets.Web) {
        $p = Get-Content $web.PackageJson -Raw | ConvertFrom-Json
        $wv = [string]$p.version
        $entries.Add([PSCustomObject]@{ Type = "Web"; Label = "Website"; Version = $wv; Extra = "" })
        $versionFiles.Add((Get-RepoRelativePath $web.PackageJson))
    }

    foreach ($b in $Targets.Bundle) {
        $bv = $null
        if ($b.PackageJson -and (Test-Path $b.PackageJson)) {
            try {
                $p = Get-Content $b.PackageJson -Raw | ConvertFrom-Json
                $bv = [string](Get-Prop $p "version")
                if ($bv) { $versionFiles.Add((Get-RepoRelativePath $b.PackageJson)) }
            } catch {}
        }
        if (-not $bv -and $b.PyProject -and (Test-Path $b.PyProject)) {
            $pyText = Get-Content $b.PyProject -Raw
            if ($pyText -match '(?m)^version\s*=\s*"([^"]+)"') {
                $bv = $Matches[1].Trim()
                $versionFiles.Add((Get-RepoRelativePath $b.PyProject))
            }
        }
        if (-not $bv -and (Test-Path $b.VersionFile)) {
            $bv = (Get-Content $b.VersionFile -Raw).Trim()
            if ($bv) { $versionFiles.Add((Get-RepoRelativePath $b.VersionFile)) }
        }
        if (-not $bv) {
            $gitVer = Get-LatestGitNumericVersion
            $bv = if ($gitVer) { $gitVer } else { "1.0.0" }
        }
        $entries.Add([PSCustomObject]@{ Type = "Bundle"; Label = "Bundle"; Version = $bv; Extra = "" })
    }

    foreach ($aux in $Targets.AuxFiles) {
        $rel = Get-RepoRelativePath $aux.Path
        if ($versionFiles -contains $rel) { continue }
        if ($aux.Kind -eq "PackageJson") {
            $p = Get-Content $aux.Path -Raw | ConvertFrom-Json
            $av = [string](Get-Prop $p "version")
            if ($av) {
                $entries.Add([PSCustomObject]@{ Type = "Aux"; Label = $aux.Label; Version = $av; Extra = "" })
                $versionFiles.Add($rel)
            }
        } elseif ($aux.Kind -eq "PyProject") {
            $pyText = Get-Content $aux.Path -Raw
            if ($pyText -match '(?m)^version\s*=\s*"([^"]+)"') {
                $entries.Add([PSCustomObject]@{ Type = "Aux"; Label = $aux.Label; Version = $Matches[1].Trim(); Extra = "" })
                $versionFiles.Add($rel)
            }
        }
    }

    $distinct = @($entries | ForEach-Object { $_.Version } | Select-Object -Unique)
    $primary = if ($entries.Count -gt 0) { $entries[0].Version } else { "1.0.0" }

    return [PSCustomObject]@{
        Entries      = $entries
        VersionFiles = @($versionFiles | Select-Object -Unique)
        Distinct     = $distinct
        VersionsDiff = (@($distinct).Count -gt 1)
        Primary      = $primary
    }
}

function Set-RepoVersions {
    param(
        [PSCustomObject]$Targets,
        [string]$NewVersion
    )

    if ($NewVersion -notmatch '^\d+(\.\d+){1,3}$') {
        throw "Version '$NewVersion' must be numeric dotted version (e.g. 2.2.0)."
    }

    Write-Step "Updating component versions to $NewVersion..."

    foreach ($w in $Targets.Windows) {
        foreach ($cs in $w.CsprojFiles) {
            $t = Get-Content $cs.FullName -Raw
            if ($t -match '<Version>[^<]+</Version>') {
                $updated = [regex]::Replace($t, '<Version>[^<]+</Version>', "<Version>$NewVersion</Version>", 1)
                Write-Utf8File -Path $cs.FullName -Content $updated
            }
        }
        if ($w.CMakeFile) {
            $t = Get-Content $w.CMakeFile -Raw
            $updated = [regex]::Replace($t, '(project\([^\)]*?\bVERSION\s+)[0-9]+(?:\.[0-9]+){1,3}', "`${1}$NewVersion", 1)
            Write-Utf8File -Path $w.CMakeFile -Content $updated
        }
        $instText = Get-Content $w.InstallerScript -Raw
        $instUpdated = $instText
        if ($instUpdated -match '\[string\]\$Version\s*=\s*"[^"]+"') {
            $instUpdated = [regex]::Replace($instUpdated, '(\[string\]\$Version\s*=\s*)"[^"]+"', "`${1}`"$NewVersion`"", 1)
        }
        if ($instUpdated -match '\$version\s*=\s*"[^"]+"') {
            $instUpdated = [regex]::Replace($instUpdated, '(\$version\s*=\s*)"[^"]+"', "`${1}`"$NewVersion`"", 1)
        }
        if ($instUpdated -ne $instText) {
            Write-Utf8File -Path $w.InstallerScript -Content $instUpdated
        }
    }

    foreach ($a in $Targets.Android) {
        $gText = Get-Content $a.GradleFile -Raw
        $oldVer = if ($gText -match 'versionName\s*=?\s*"([^"]+)"') { $Matches[1].Trim() } else { "" }
        $oldCode = if ($gText -match 'versionCode\s*=?\s*(\d+)') { [int]$Matches[1] } else { 0 }
        $newCode = if ($oldVer -ne $NewVersion) { $oldCode + 1 } else { $oldCode }
        $gUpdated = [regex]::Replace($gText, '(versionCode\s*=?\s*)\d+', "`${1}$newCode", 1)
        $gUpdated = [regex]::Replace($gUpdated, '(versionName\s*=?\s*)"[^"]+"', "`${1}`"$NewVersion`"", 1)
        Write-Utf8File -Path $a.GradleFile -Content $gUpdated

        foreach ($wm in $a.WearModules) {
            $wText = Get-Content $wm.GradleFile -Raw
            $wOldVer = if ($wText -match 'versionName\s*=?\s*"([^"]+)"') { $Matches[1].Trim() } else { "" }
            $wOldCode = if ($wText -match 'versionCode\s*=?\s*(\d+)') { [int]$Matches[1] } else { 0 }
            $wNewCode = if ($wOldVer -ne $NewVersion) { $wOldCode + 1 } else { $wOldCode }
            $wUpdated = [regex]::Replace($wText, '(versionCode\s*=?\s*)\d+', "`${1}$wNewCode", 1)
            $wUpdated = [regex]::Replace($wUpdated, '(versionName\s*=?\s*)"[^"]+"', "`${1}`"$NewVersion`"", 1)
            Write-Utf8File -Path $wm.GradleFile -Content $wUpdated
        }
    }

    foreach ($u in $Targets.Unity) {
        $uText = Get-Content $u.SettingsPath -Raw
        $oldVer = if ($uText -match '(?m)^\s*bundleVersion:\s*(\S+)') { $Matches[1].Trim() } else { "" }
        $oldCode = if ($uText -match '(?m)^\s*AndroidBundleVersionCode:\s*(\d+)') { [int]$Matches[1] } else { 1 }
        $newCode = if ($oldVer -ne $NewVersion) { $oldCode + 1 } else { $oldCode }
        $uUpdated = [regex]::Replace($uText, '(?m)^(\s*bundleVersion:\s*)\S+', "`${1}$NewVersion", 1)
        if ($uUpdated -match '(?m)^\s*AndroidBundleVersionCode:\s*\d+') {
            $uUpdated = [regex]::Replace($uUpdated, '(?m)^(\s*AndroidBundleVersionCode:\s*)\d+', "`${1}$newCode", 1)
        }
        Write-Utf8File -Path $u.SettingsPath -Content $uUpdated
    }

    foreach ($g in $Targets.Godot) {
        $gText = Get-Content $g.ProjectFile -Raw
        if ($gText -match '(?m)^config/version="[^"]*"') {
            $gUpdated = [regex]::Replace($gText, '(?m)^(config/version=)"[^"]*"', "`${1}`"$NewVersion`"", 1)
        } elseif ($gText -match '(?m)^config/name=.*$') {
            $gUpdated = [regex]::Replace($gText, '(?m)^(config/name=.*)$', "`$1`nconfig/version=`"$NewVersion`"", 1)
        } else {
            $gUpdated = $gText + "`nconfig/version=`"$NewVersion`"`n"
        }
        Write-Utf8File -Path $g.ProjectFile -Content $gUpdated
    }

    foreach ($c in $Targets.Chrome) {
        $mText = Get-Content $c.ManifestPath -Raw
        $mUpdated = [regex]::Replace($mText, '("version"\s*:\s*)"[^"]+"', "`${1}`"$NewVersion`"", 1)
        Write-Utf8File -Path $c.ManifestPath -Content $mUpdated
    }

    foreach ($vsc in $Targets.VSCode) {
        $pText = Get-Content $vsc.PackageJson -Raw
        $pUpdated = [regex]::Replace($pText, '("version"\s*:\s*)"[^"]+"', "`${1}`"$NewVersion`"", 1)
        Write-Utf8File -Path $vsc.PackageJson -Content $pUpdated
    }

    foreach ($web in $Targets.Web) {
        $pText = Get-Content $web.PackageJson -Raw
        $pUpdated = [regex]::Replace($pText, '("version"\s*:\s*)"[^"]+"', "`${1}`"$NewVersion`"", 1)
        Write-Utf8File -Path $web.PackageJson -Content $pUpdated
    }

    foreach ($b in $Targets.Bundle) {
        if ($b.PackageJson -and (Test-Path $b.PackageJson)) {
            $pText = Get-Content $b.PackageJson -Raw
            $pUpdated = [regex]::Replace($pText, '("version"\s*:\s*)"[^"]+"', "`${1}`"$NewVersion`"", 1)
            Write-Utf8File -Path $b.PackageJson -Content $pUpdated
        } elseif ($b.PyProject -and (Test-Path $b.PyProject)) {
            $pyText = Get-Content $b.PyProject -Raw
            $pyUpdated = [regex]::Replace($pyText, '(?m)^(version\s*=\s*)"[^"]+"', "`${1}`"$NewVersion`"", 1)
            Write-Utf8File -Path $b.PyProject -Content $pyUpdated
        } else {
            Write-Utf8File -Path $b.VersionFile -Content "$NewVersion`n"
        }
    }

    foreach ($aux in $Targets.AuxFiles) {
        if ($aux.Kind -eq "PackageJson") {
            $pText = Get-Content $aux.Path -Raw
            $pUpdated = [regex]::Replace($pText, '("version"\s*:\s*)"[^"]+"', "`${1}`"$NewVersion`"", 1)
            Write-Utf8File -Path $aux.Path -Content $pUpdated
        } elseif ($aux.Kind -eq "PyProject") {
            $pyText = Get-Content $aux.Path -Raw
            $pyUpdated = [regex]::Replace($pyText, '(?m)^(version\s*=\s*)"[^"]+"', "`${1}`"$NewVersion`"", 1)
            Write-Utf8File -Path $aux.Path -Content $pyUpdated
        }
    }

    Write-Ok "Updated all detected component versions to $NewVersion."
}

function New-PosixZipFromDirectory {
    param([string]$SourceDir, [string]$ZipPath)
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }

    $baseFull = (Resolve-Path $SourceDir).Path.TrimEnd('\', '/')
    $zip = [System.IO.Compression.ZipFile]::Open($ZipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        $files = Get-ChildItem -Path $baseFull -Recurse -File -Force | Sort-Object FullName
        foreach ($file in $files) {
            $relPath = $file.FullName.Substring($baseFull.Length).TrimStart('\', '/') -replace '\\', '/'
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip, $file.FullName, $relPath, [System.IO.Compression.CompressionLevel]::Optimal
            ) | Out-Null
        }
    }
    finally {
        $zip.Dispose()
    }
}

function Build-WindowsTarget {
    param(
        [PSCustomObject]$Target,
        [string]$DistDir,
        [string]$TargetVersion,
        [switch]$UseExisting,
        [switch]$ForceNative
    )

    Write-Step "Packaging Windows ($($Target.InstallerBase))..."
    $destSetup = Join-Path $DistDir "$($Target.InstallerBase).exe"

    if (-not $UseExisting -and $Target.BuildScript) {
        $cmdInfo = Get-Command $Target.BuildScript
        $buildArgs = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $Target.BuildScript)
        if ($cmdInfo.Parameters.ContainsKey("Configuration")) {
            $buildArgs += @("-Configuration", "Release")
        }
        if ($ForceNative -and $cmdInfo.Parameters.ContainsKey("RebuildNative")) {
            $buildArgs += "-RebuildNative"
        }
        & powershell @buildArgs | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Windows Release build failed ($($Target.BuildScript))" }
    }

    $existingCandidates = @(
        (Join-Path $Target.Dir "$($Target.InstallerBase).exe"),
        (Join-Path $Target.Dir "dist\$($Target.InstallerBase).exe")
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1

    if ($UseExisting -and $existingCandidates) {
        if ((Resolve-Path $existingCandidates).Path -ne (Resolve-Path $destSetup -ErrorAction SilentlyContinue)) {
            Copy-Item -Path $existingCandidates -Destination $destSetup -Force
        }
    }
    else {
        $instInfo = Get-Command $Target.InstallerScript
        $instArgs = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $Target.InstallerScript)
        if ($instInfo.Parameters.ContainsKey("OutputDir")) {
            $instArgs += @("-OutputDir", $DistDir)
        }
        if ($instInfo.Parameters.ContainsKey("Version") -and $TargetVersion) {
            $instArgs += @("-Version", $TargetVersion)
        }
        if ($instInfo.Parameters.ContainsKey("SkipAppBuild") -and ($UseExisting -or $Target.BuildScript)) {
            $instArgs += "-SkipAppBuild"
        }
        & powershell @instArgs | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Windows installer build failed ($($Target.InstallerScript))" }

        if (-not (Test-Path $destSetup)) {
            $produced = @(
                (Join-Path $Target.Dir "$($Target.InstallerBase).exe"),
                (Join-Path $Target.Dir "dist\$($Target.InstallerBase).exe")
            ) | Where-Object { Test-Path $_ } | Select-Object -First 1
            if ($produced) {
                Copy-Item -Path $produced -Destination $destSetup -Force
            }
        }
    }

    if (-not (Test-Path $destSetup)) {
        throw "Expected Windows installer not produced: $destSetup"
    }

    $sig = Get-AuthenticodeSignature -FilePath $destSetup
    $sizeMb = [Math]::Round((Get-Item $destSetup).Length / 1MB, 2)
    Write-Ok "Windows installer ready ($sizeMb MB, Signature: $($sig.Status)): $destSetup"
    return $destSetup
}

function Build-AndroidTarget {
    param(
        [PSCustomObject]$Target,
        [string]$DistDir,
        [string]$AndroidVersion,
        [string]$WearVersion = "",
        [switch]$UseExisting,
        [switch]$ForceNative
    )

    Write-Step "Packaging Android ($RepoName v$AndroidVersion)..."
    $androidRoot = $Target.Dir
    $apkDir = Join-Path $androidRoot "app\build\outputs\apk\release"
    $destApk = Join-Path $DistDir "$RepoName-Android-v$AndroidVersion.apk"
    $outputs = New-Object System.Collections.Generic.List[string]

    if (-not $UseExisting) {
        $nativeScript = Join-Path $androidRoot "scripts\build-aether-android.ps1"
        if (Test-Path $nativeScript) {
            $arm64Lib = Join-Path $androidRoot "app\src\main\jniLibs\arm64-v8a\libaether.so"
            $x64Lib = Join-Path $androidRoot "app\src\main\jniLibs\x86_64\libaether.so"
            if ($ForceNative -or -not (Test-Path $arm64Lib) -or -not (Test-Path $x64Lib)) {
                Write-Step "Building Android native Aether libraries..."
                & powershell -NoProfile -ExecutionPolicy Bypass -File $nativeScript | Out-Host
                if ($LASTEXITCODE -ne 0) { throw "Android native build failed with exit code $LASTEXITCODE" }
            }
        }

        if (-not $env:JAVA_HOME -or -not (Test-Path (Join-Path $env:JAVA_HOME "bin\java.exe"))) {
            foreach ($candidate in @("C:\Program Files\Android\Android Studio\jbr", "$env:LOCALAPPDATA\Programs\Android Studio\jbr")) {
                if (Test-Path (Join-Path $candidate "bin\java.exe")) { $env:JAVA_HOME = $candidate; break }
            }
        }
        if ($env:JAVA_HOME -and (Test-Path (Join-Path $env:JAVA_HOME "bin\java.exe"))) {
            $javaBin = Join-Path $env:JAVA_HOME "bin"
            if ($env:PATH -notlike "*$javaBin*") { $env:PATH = "$javaBin;$env:PATH" }
        }
        if (-not $env:ANDROID_HOME -and -not $env:ANDROID_SDK_ROOT) {
            foreach ($candidate in @((Join-Path $env:LOCALAPPDATA "Android\Sdk"), "C:\Android\sdk")) {
                if (Test-Path $candidate) { $env:ANDROID_HOME = $candidate; break }
            }
        }

        $gradlew = Join-Path $androidRoot "gradlew.bat"
        $gradleExe = if (Test-Path $gradlew) {
            ".\gradlew.bat"
        } else {
            $cached = Get-ChildItem "$env:USERPROFILE\.gradle\wrapper\dists" -Filter "gradle.bat" -Recurse -ErrorAction SilentlyContinue |
                Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
            if ($cached) { $cached } else { (Get-Command gradle -ErrorAction Stop).Source }
        }

        $gradleTasks = @(":app:assembleRelease")
        foreach ($wm in $Target.WearModules) {
            $gradleTasks += ":$($wm.Name):assembleRelease"
        }

        Push-Location $androidRoot
        try {
            Remove-Item Env:\ANDROID_PREFS_ROOT -ErrorAction SilentlyContinue
            & $gradleExe @gradleTasks --no-daemon --no-build-cache --no-watch-fs | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Android Gradle $($gradleTasks -join ' ') failed with exit code $LASTEXITCODE" }
        }
        finally {
            Pop-Location
        }
    }

    $sourceApk = @(
        (Join-Path $apkDir "app-release.apk"),
        (Join-Path $apkDir "app-release-unsigned.apk")
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1

    if (-not $sourceApk) {
        $fallbackApk = Get-ChildItem -Path $apkDir -Filter "*.apk" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($fallbackApk) { $sourceApk = $fallbackApk.FullName }
    }
    if (-not $sourceApk) {
        throw "Android Release APK not found in $apkDir. Run without -SkipBuild."
    }

    Copy-Item -Path $sourceApk -Destination $destApk -Force
    $sizeMb = [Math]::Round((Get-Item $destApk).Length / 1MB, 2)
    Write-Ok "Android Release APK ready ($sizeMb MB): $destApk"
    $outputs.Add($destApk)

    foreach ($wm in $Target.WearModules) {
        $wearDir = Join-Path $androidRoot "$($wm.Name)\build\outputs\apk\release"
        $wearSrc = @(
            (Join-Path $wearDir "$($wm.Name)-release.apk"),
            (Join-Path $wearDir "$($wm.Name)-release-unsigned.apk")
        ) | Where-Object { Test-Path $_ } | Select-Object -First 1
        if (-not $wearSrc) {
            $fb = Get-ChildItem -Path $wearDir -Filter "*.apk" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
            if ($fb) { $wearSrc = $fb.FullName }
        }
        if ($wearSrc) {
            $wVer = if ($WearVersion) { $WearVersion } else { $AndroidVersion }
            $wLabel = if ($wm.Name -eq "wear-relay") { "WearRelay" } else { "Wear" }
            $destWear = Join-Path $DistDir "$RepoName-$wLabel-v$wVer.apk"
            Copy-Item -Path $wearSrc -Destination $destWear -Force
            $wSizeMb = [Math]::Round((Get-Item $destWear).Length / 1MB, 2)
            Write-Ok "Android $wLabel APK ready ($wSizeMb MB): $destWear"
            $outputs.Add($destWear)
        }
    }

    return $outputs.ToArray()
}

function Build-UnityTarget {
    param(
        [PSCustomObject]$Target,
        [string]$DistDir,
        [string]$UnityVersion,
        [switch]$UseExisting
    )

    Write-Step "Packaging Unity ($RepoName v$UnityVersion)..."
    $outputs = New-Object System.Collections.Generic.List[string]
    $buildsRoot = Join-Path $Target.Dir "Builds"

    if ($Target.WinBuildScript) {
        $winCmd = Get-Command $Target.WinBuildScript
        $hasSkipUnity = $winCmd.Parameters.ContainsKey("SkipUnityBuild")
        $runWinBuild = (-not $UseExisting)

        if ($UseExisting -and $hasSkipUnity) {
            $existingWinExe = Get-ChildItem -Path $buildsRoot -Filter "*.exe" -Recurse -Depth 2 -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -notlike "UnityCrashHandler*" } | Select-Object -First 1
            $existingZip = Get-ChildItem -Path $buildsRoot -Filter "*-Win64.zip" -ErrorAction SilentlyContinue | Select-Object -First 1
            if (-not $existingZip -and $existingWinExe) {
                $runWinBuild = $true
            }
        }

        if ($runWinBuild) {
            $bArgs = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $Target.WinBuildScript)
            if ($winCmd.Parameters.ContainsKey("Configuration")) { $bArgs += @("-Configuration", "Release") }
            if ($winCmd.Parameters.ContainsKey("NoDeploy")) { $bArgs += "-NoDeploy" }
            if ($UseExisting -and $hasSkipUnity) { $bArgs += "-SkipUnityBuild" }
            & powershell @bArgs | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Unity Windows build failed ($($Target.WinBuildScript))" }
        }

        $winZip = Get-ChildItem -Path $buildsRoot -Filter "*-Win64.zip" -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($winZip) {
            $destWinZip = Join-Path $DistDir $winZip.Name
            Copy-Item -Path $winZip.FullName -Destination $destWinZip -Force
            $sizeMb = [Math]::Round((Get-Item $destWinZip).Length / 1MB, 2)
            Write-Ok "Unity Win64 ZIP ready ($sizeMb MB): $destWinZip"
            $outputs.Add($destWinZip)
        }
        else {
            $winSubdir = @((Join-Path $buildsRoot "Windows"), (Join-Path $buildsRoot "Win64")) |
                Where-Object { Test-Path $_ } | Select-Object -First 1
            if ($winSubdir -and (Get-ChildItem -Path $winSubdir -Filter "*.exe" -ErrorAction SilentlyContinue | Where-Object { $_.Name -notlike "UnityCrashHandler*" })) {
                $stageDir = Join-Path $env:TEMP "xPackage-Stage\$RepoName\unity-win64"
                if (Test-Path $stageDir) { Remove-Item -Path $stageDir -Recurse -Force }
                New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
                & robocopy $winSubdir $stageDir /MIR /XD "*_BackUpThisFolder_ButDontShipItWithYourGame" "*_BurstDebugInformation_DoNotShip" /XF "*.pdb" /NFL /NDL /NJH /NJS /NP | Out-Null
                if ($LASTEXITCODE -ge 8) { throw "robocopy failed staging Unity Windows build" }
                $destWinZip = Join-Path $DistDir "$RepoName-v$UnityVersion-Win64.zip"
                New-PosixZipFromDirectory -SourceDir $stageDir -ZipPath $destWinZip
                $sizeMb = [Math]::Round((Get-Item $destWinZip).Length / 1MB, 2)
                Write-Ok "Unity Win64 ZIP ready ($sizeMb MB): $destWinZip"
                $outputs.Add($destWinZip)
            }
            elseif (-not $Target.AndroidBuildScript) {
                throw "Unity Win64 build/ZIP not found in $buildsRoot. Run without -SkipBuild."
            }
        }
    }

    if ($Target.AndroidBuildScript) {
        if (-not $UseExisting) {
            $andCmd = Get-Command $Target.AndroidBuildScript
            $aArgs = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $Target.AndroidBuildScript)
            if ($andCmd.Parameters.ContainsKey("Configuration")) { $aArgs += @("-Configuration", "Release") }
            & powershell @aArgs | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Unity Android build failed ($($Target.AndroidBuildScript))" }
        }
        $apkSrc = Get-ChildItem -Path (Join-Path $buildsRoot "Android") -Filter "*.apk" -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($apkSrc) {
            $destApk = Join-Path $DistDir "$RepoName-Android-v$UnityVersion.apk"
            Copy-Item -Path $apkSrc.FullName -Destination $destApk -Force
            $sizeMb = [Math]::Round((Get-Item $destApk).Length / 1MB, 2)
            Write-Ok "Unity Android APK ready ($sizeMb MB): $destApk"
            $outputs.Add($destApk)
        } elseif ($outputs.Count -eq 0) {
            throw "Unity Android APK not found in $(Join-Path $buildsRoot 'Android'). Run without -SkipBuild."
        }
    }

    if ($outputs.Count -eq 0) {
        throw "No Unity build artifacts found in $buildsRoot. Run without -SkipBuild."
    }
    return $outputs.ToArray()
}

function Build-GodotTarget {
    param(
        [PSCustomObject]$Target,
        [string]$DistDir,
        [string]$GodotVersion,
        [switch]$UseExisting
    )

    Write-Step "Packaging Godot ($RepoName v$GodotVersion)..."
    if (-not $UseExisting -and $Target.BuildScript) {
        $bInfo = Get-Command $Target.BuildScript
        if ($bInfo.Parameters.ContainsKey("ValidateOnly")) {
            & powershell -NoProfile -ExecutionPolicy Bypass -File $Target.BuildScript -ValidateOnly | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Godot validation failed ($($Target.BuildScript))" }
        }
    }

    $stageRoot = Join-Path $env:TEMP "xPackage-Stage\$RepoName\godot"
    if (Test-Path $stageRoot) { Remove-Item -Path $stageRoot -Recurse -Force }
    New-Item -ItemType Directory -Path $stageRoot -Force | Out-Null

    $robocopyArgs = @(
        $Target.Dir,
        $stageRoot,
        "/MIR",
        "/XD", ".git", ".godot", ".idea", ".vs", ".vscode", "dist", "Builds", "build", "Logs", "logs", "Backups",
        "/XF", ".package.ps1", ".build.ps1", ".gitignore", "*.log", "*.tmp", "*.bak", ".env*", "settings.json",
        "/NFL", "/NDL", "/NJH", "/NJS", "/NP"
    )
    & robocopy @robocopyArgs | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed while staging Godot bundle (exit code $LASTEXITCODE)" }

    $destZip = Join-Path $DistDir "$RepoName-v$GodotVersion.zip"
    New-PosixZipFromDirectory -SourceDir $stageRoot -ZipPath $destZip
    $sizeMb = [Math]::Round((Get-Item $destZip).Length / 1MB, 2)
    Write-Ok "Godot release bundle ZIP ready ($sizeMb MB): $destZip"
    return $destZip
}

function Build-ChromeTarget {
    param(
        [PSCustomObject]$Target,
        [string]$DistDir,
        [string]$ChromeVersion,
        [switch]$CreateCrx
    )

    Write-Step "Packaging Chrome Extension ($RepoName v$ChromeVersion)..."
    $extSource = $Target.Dir
    $stageRoot = Join-Path $env:TEMP "xPackage-Stage\$RepoName\chrome-extension"
    if (Test-Path $stageRoot) { Remove-Item -Path $stageRoot -Recurse -Force }
    New-Item -ItemType Directory -Path $stageRoot -Force | Out-Null

    $robocopyArgs = @(
        $extSource,
        $stageRoot,
        "/MIR",
        "/XD", "tests", ".git", ".idea", ".vs", ".vscode", "node_modules", "dist", "build", "artifacts",
        "/XF", ".build.ps1", ".package.ps1", ".gitignore", "*.test.js", "*.crx", "*.zip", "*.pem", "extension_key.json", ".extension-key.xml",
        "/NFL", "/NDL", "/NJH", "/NJS", "/NP"
    )
    & robocopy @robocopyArgs | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed while staging Chrome extension (exit code $LASTEXITCODE)" }

    $manifest = Get-Content (Join-Path $stageRoot "manifest.json") -Raw | ConvertFrom-Json
    $strictRelPaths = New-Object System.Collections.Generic.List[string]
    $bg = Get-Prop $manifest "background"
    if (Get-Prop $bg "service_worker") { $strictRelPaths.Add([string](Get-Prop $bg "service_worker")) }
    if (Get-Prop $manifest "options_page") { $strictRelPaths.Add([string](Get-Prop $manifest "options_page")) }
    $optUi = Get-Prop $manifest "options_ui"
    if (Get-Prop $optUi "page") { $strictRelPaths.Add([string](Get-Prop $optUi "page")) }
    $action = Get-Prop $manifest "action"
    if (Get-Prop $action "default_popup") { $strictRelPaths.Add([string](Get-Prop $action "default_popup")) }
    foreach ($iconSet in @((Get-Prop $manifest "icons"), (Get-Prop $action "default_icon"))) {
        if ($iconSet) { foreach ($prop in $iconSet.PSObject.Properties) { $strictRelPaths.Add([string]$prop.Value) } }
    }
    $csList = Get-Prop $manifest "content_scripts"
    if ($csList) {
        foreach ($cs in $csList) {
            $jsList = Get-Prop $cs "js"
            $cssList = Get-Prop $cs "css"
            if ($jsList)  { foreach ($f in $jsList)  { $strictRelPaths.Add([string]$f) } }
            if ($cssList) { foreach ($f in $cssList) { $strictRelPaths.Add([string]$f) } }
        }
    }
    $dnr = Get-Prop $manifest "declarative_net_request"
    $dnrRules = Get-Prop $dnr "rule_resources"
    if ($dnrRules) {
        foreach ($rr in $dnrRules) { if (Get-Prop $rr "path") { $strictRelPaths.Add([string](Get-Prop $rr "path")) } }
    }
    foreach ($rel in ($strictRelPaths | Select-Object -Unique)) {
        if (-not (Test-Path (Join-Path $stageRoot ($rel -replace '/', '\')))) {
            throw "manifest.json references missing file in staged Chrome extension: $rel"
        }
    }
    $warList = Get-Prop $manifest "web_accessible_resources"
    if ($warList) {
        foreach ($war in $warList) {
            $resList = Get-Prop $war "resources"
            if ($resList) {
                foreach ($res in $resList) {
                    $checkRes = Join-Path $stageRoot ($res -replace '/', '\')
                    if (-not (Test-Path $checkRes)) {
                        Write-Warn "web_accessible_resources entry not found in package: $res"
                    }
                }
            }
        }
    }

    $destZip = Join-Path $DistDir "$RepoName-Chrome-v$ChromeVersion.zip"
    New-PosixZipFromDirectory -SourceDir $stageRoot -ZipPath $destZip
    $zipKb = [Math]::Round((Get-Item $destZip).Length / 1KB, 1)
    Write-Ok "Chrome Extension ZIP ready ($zipKb KB): $destZip"

    $outputs = @($destZip)

    if ($CreateCrx) {
        $browserExe = @(
            "C:\Program Files\Google\Chrome\Application\chrome.exe",
            "C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
            "C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            "C:\Program Files\Microsoft\Edge\Application\msedge.exe"
        ) | Where-Object { Test-Path $_ } | Select-Object -First 1
        if (-not $browserExe) { throw "Chrome or Edge executable not found; cannot build .crx." }

        $keyDir = Join-Path $env:LOCALAPPDATA "$RepoName\keys"
        New-Item -ItemType Directory -Path $keyDir -Force | Out-Null
        $pemPath = Join-Path $keyDir "chrome-extension.pem"
        $tempProfile = Join-Path $env:TEMP "xPackage-Stage\$RepoName\crx-profile"
        New-Item -ItemType Directory -Path $tempProfile -Force | Out-Null

        $packArgs = @("--user-data-dir=$tempProfile", "--no-first-run", "--pack-extension=$stageRoot")
        if (Test-Path $pemPath) { $packArgs += "--pack-extension-key=$pemPath" }

        $proc = Start-Process -FilePath $browserExe -ArgumentList $packArgs -Wait -PassThru -NoNewWindow
        if ($proc.ExitCode -ne 0) { throw "Browser --pack-extension exited with code $($proc.ExitCode)" }

        $generatedCrx = "$stageRoot.crx"
        $generatedPem = "$stageRoot.pem"
        if (-not (Test-Path $generatedCrx)) { throw "Expected .crx was not produced at $generatedCrx" }
        if ((Test-Path $generatedPem) -and -not (Test-Path $pemPath)) {
            Move-Item -Path $generatedPem -Destination $pemPath -Force
            Write-Ok "Saved private extension signing key locally (NOT in dist/): $pemPath"
        }
        elseif (Test-Path $generatedPem) { Remove-Item -Path $generatedPem -Force }

        $destCrx = Join-Path $DistDir "$RepoName-Chrome-v$ChromeVersion.crx"
        Move-Item -Path $generatedCrx -Destination $destCrx -Force
        $crxKb = [Math]::Round((Get-Item $destCrx).Length / 1KB, 1)
        Write-Ok "Chrome Extension CRX ready ($crxKb KB): $destCrx"
        $outputs += $destCrx
    }

    return $outputs
}

function Build-VSCodeTarget {
    param(
        [PSCustomObject]$Target,
        [string]$DistDir,
        [string]$VSCodeVersion,
        [switch]$UseExisting
    )

    Write-Step "Packaging VS Code Extension ($($Target.PackageName) v$VSCodeVersion)..."
    $destVsix = Join-Path $DistDir "$($Target.PackageName)-$VSCodeVersion.vsix"

    if (-not $UseExisting) {
        Push-Location $Target.Dir
        try {
            if (-not (Test-Path (Join-Path $Target.Dir "node_modules"))) {
                & npm install | Out-Host
                if ($LASTEXITCODE -ne 0) { throw "npm install failed." }
            }
            & npm run compile | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "npm run compile failed." }
            & npx @vscode/vsce package --no-dependencies --allow-missing-repository --out $destVsix | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "vsce package failed." }
        }
        finally {
            Pop-Location
        }
    }
    else {
        $existingVsix = Get-ChildItem -Path $Target.Dir -Filter "*.vsix" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if (-not $existingVsix) { throw "No .vsix found in $($Target.Dir). Run without -SkipBuild." }
        Copy-Item -Path $existingVsix.FullName -Destination $destVsix -Force
    }

    $sizeKb = [Math]::Round((Get-Item $destVsix).Length / 1KB, 1)
    Write-Ok "VS Code VSIX ready ($sizeKb KB): $destVsix"
    return $destVsix
}

function Build-WebTarget {
    param(
        [PSCustomObject]$Target,
        [string]$DistDir,
        [string]$WebVersion,
        [switch]$UseExisting
    )

    Write-Step "Packaging Web Bundle ($RepoName v$WebVersion)..."
    if (-not $UseExisting -and (Test-Path $Target.PackageJson)) {
        $pkg = Get-Content $Target.PackageJson -Raw | ConvertFrom-Json
        $scripts = Get-Prop $pkg "scripts"
        Push-Location $Target.Dir
        try {
            if (Get-Prop $scripts "build:css") {
                & npm run build:css | Out-Host
                if ($LASTEXITCODE -ne 0) { throw "npm run build:css failed." }
            } elseif (Get-Prop $scripts "build") {
                & npm run build | Out-Host
                if ($LASTEXITCODE -ne 0) { throw "npm run build failed." }
            }
        }
        finally {
            Pop-Location
        }
    }

    $stageRoot = Join-Path $env:TEMP "xPackage-Stage\$RepoName\web"
    if (Test-Path $stageRoot) { Remove-Item -Path $stageRoot -Recurse -Force }
    New-Item -ItemType Directory -Path $stageRoot -Force | Out-Null

    $robocopyArgs = @(
        $Target.Dir,
        $stageRoot,
        "/MIR",
        "/XD", ".git", ".idea", ".vs", ".vscode", "node_modules", "dist", "tools",
        "/XF", ".package.ps1", ".build.ps1", "*.ps1", "*.bat", ".env*", "package-lock.json",
        "/NFL", "/NDL", "/NJH", "/NJS", "/NP"
    )
    & robocopy @robocopyArgs | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed while staging web bundle (exit code $LASTEXITCODE)" }

    $destZip = Join-Path $DistDir "$RepoName-v$WebVersion.zip"
    New-PosixZipFromDirectory -SourceDir $stageRoot -ZipPath $destZip
    $sizeMb = [Math]::Round((Get-Item $destZip).Length / 1MB, 2)
    Write-Ok "Web ZIP ready ($sizeMb MB): $destZip"
    return $destZip
}

function Build-BundleTarget {
    param(
        [PSCustomObject]$Target,
        [string]$DistDir,
        [string]$BundleVersion,
        [switch]$UseExisting
    )

    Write-Step "Packaging Release Bundle ($RepoName v$BundleVersion)..."

    if (-not $UseExisting) {
        if ($Target.PackageJson -and (Test-Path $Target.PackageJson)) {
            $pkg = Get-Content $Target.PackageJson -Raw | ConvertFrom-Json
            $scripts = Get-Prop $pkg "scripts"
            if (Get-Prop $scripts "check") {
                Push-Location $Target.Dir
                try {
                    & npm run check | Out-Host
                    if ($LASTEXITCODE -ne 0) { throw "npm run check failed." }
                }
                finally {
                    Pop-Location
                }
            }
        }

        $psFiles = @(Get-ChildItem -Path $Target.Dir -Filter "*.ps1" -Recurse -Force -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch '\\(\.git|dist|build|node_modules|\.venv|Backups)\\' -and $_.Name -ne ".package.ps1" })
        if ($psFiles.Count -gt 0) {
            $pwshExe = Get-Command pwsh -ErrorAction SilentlyContinue
            foreach ($psf in $psFiles) {
                $t = $null; $e = $null
                [void][System.Management.Automation.Language.Parser]::ParseFile($psf.FullName, [ref]$t, [ref]$e)
                if ($e -and $e.Count -gt 0) {
                    if ($pwshExe) {
                        $quoted = $psf.FullName.Replace("'", "''")
                        $chkScript = "`$t=`$null;`$e=`$null;[void][System.Management.Automation.Language.Parser]::ParseFile('$quoted',[ref]`$t,[ref]`$e);if(`$e.Count -gt 0){exit 1}"
                        $null = Invoke-QuietNative { & $pwshExe.Source -NoProfile -Command $chkScript }
                        if ($LASTEXITCODE -ne 0) {
                            throw "PowerShell syntax error in $($psf.FullName): $($e[0].Message)"
                        }
                    } else {
                        throw "PowerShell syntax error in $($psf.FullName): $($e[0].Message)"
                    }
                }
            }
            Write-Ok "Validated $($psFiles.Count) PowerShell script(s)."
        }

        $pyFiles = @(Get-ChildItem -Path $Target.Dir -Filter "*.py" -Recurse -Force -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch '\\(\.git|dist|build|node_modules|\.venv|venv|__pycache__|Backups)\\' })
        if ($pyFiles.Count -gt 0) {
            $pyExe = Get-Command python -ErrorAction SilentlyContinue
            if (-not $pyExe) { $pyExe = Get-Command py -ErrorAction SilentlyContinue }
            if ($pyExe) {
                $pyArgs = if ($pyExe.Name -eq "py.exe") { @("-3", "-B", "-m", "py_compile") } else { @("-B", "-m", "py_compile") }
                $pyPaths = @($pyFiles | ForEach-Object { $_.FullName })
                & $pyExe.Source @pyArgs @pyPaths | Out-Host
                if ($LASTEXITCODE -ne 0) { throw "Python syntax check failed." }
                Write-Ok "Validated $($pyFiles.Count) Python file(s)."
            }
        }
    }

    $stageRoot = Join-Path $env:TEMP "xPackage-Stage\$RepoName\bundle"
    if (Test-Path $stageRoot) { Remove-Item -Path $stageRoot -Recurse -Force }
    New-Item -ItemType Directory -Path $stageRoot -Force | Out-Null

    $excludeDirPattern = '(^|[\\/])(\.git|\.idea|\.vs|\.vscode|\.run|\.artifacts|\.claude|\.codegraph|\.playwright-mcp|node_modules|\.venv|venv|__pycache__|\.pytest_cache|dist|build|artifacts|Backups|Certs|certs|secrets|credentials|data|Logs|logs|tmp)([\\/]|$)'
    $excludeFilePattern = '(^|[\\/])(\.package\.ps1|\.build[^\\/]*\.ps1|settings\.json|player_profile\.json|extension_key\.json|\.extension-key\.xml|cloudflare\.ini|\.env.*|.*credentials.*\.json|.*secret.*\.json|.*\.(pfx|key|pem|p12|jks|keystore|kdbx|db|sqlite|sqlite3|log|lnk|bak|tmp|crx))$'

    $usedGit = $false
    if ((Test-Path (Join-Path $Target.Dir ".git")) -and (Get-Command git -ErrorAction SilentlyContinue)) {
        $relList = @(Invoke-QuietNative { & git -C $Target.Dir ls-files --cached --others --exclude-standard })
        if ($LASTEXITCODE -eq 0) {
            $usedGit = $true
            foreach ($rel in $relList) {
                if ([string]::IsNullOrWhiteSpace($rel)) { continue }
                if ($rel -match $excludeDirPattern -or $rel -match $excludeFilePattern) { continue }
                $src = Join-Path $Target.Dir ($rel -replace '/', '\')
                if (Test-Path $src -PathType Leaf) {
                    $dst = Join-Path $stageRoot ($rel -replace '/', '\')
                    $dstParent = Split-Path -Parent $dst
                    if ($dstParent -and -not (Test-Path $dstParent)) {
                        New-Item -ItemType Directory -Path $dstParent -Force | Out-Null
                    }
                    Copy-Item -Path $src -Destination $dst -Force
                }
            }
        }
        $global:LASTEXITCODE = 0
    }

    if (-not $usedGit) {
        $robocopyArgs = @(
            $Target.Dir,
            $stageRoot,
            "/MIR",
            "/XD", ".git", ".idea", ".vs", ".vscode", ".run", "node_modules", ".venv", "venv", "__pycache__", "dist", "build", "artifacts", "Backups", "Certs", "certs", "secrets", "credentials", "data", "Logs", "logs", "tmp",
            "/XF", ".package.ps1", ".build*.ps1", ".env*", "settings.json", "player_profile.json", "extension_key.json", ".extension-key.xml", "cloudflare.ini", "*credentials*.json", "*secret*.json", "*.pfx", "*.key", "*.pem", "*.p12", "*.jks", "*.keystore", "*.kdbx", "*.db", "*.sqlite*", "*.log", "*.lnk", "*.bak", "*.tmp", "*.crx",
            "/NFL", "/NDL", "/NJH", "/NJS", "/NP"
        )
        & robocopy @robocopyArgs | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "robocopy failed while staging release bundle (exit code $LASTEXITCODE)" }
    }

    $stagedCount = @(Get-ChildItem -Path $stageRoot -Recurse -File -Force).Count
    if ($stagedCount -eq 0) { throw "No releasable files found in $RepoName after filtering secrets and build artifacts." }

    $destZip = Join-Path $DistDir "$RepoName-v$BundleVersion.zip"
    New-PosixZipFromDirectory -SourceDir $stageRoot -ZipPath $destZip
    $sizeText = if ((Get-Item $destZip).Length -ge 1MB) { "$([Math]::Round((Get-Item $destZip).Length / 1MB, 2)) MB" } else { "$([Math]::Round((Get-Item $destZip).Length / 1KB, 1)) KB" }
    Write-Ok "Release bundle ZIP ready ($sizeText, $stagedCount files): $destZip"
    return $destZip
}

function Write-ChecksumsAndNotes {
    param(
        [string]$DistDir,
        [string]$ReleaseTag,
        [PSCustomObject]$VersionInfo,
        [string[]]$ArtifactPaths
    )

    Write-Step "Generating SHA256SUMS.txt and RELEASE_NOTES.md..."
    $checksumPath = Join-Path $DistDir "SHA256SUMS.txt"
    $sumLines = New-Object System.Collections.Generic.List[string]
    $hashRows = New-Object System.Collections.Generic.List[string]

    foreach ($path in $ArtifactPaths) {
        $item = Get-Item $path
        $hash = (Get-FileHash -Path $path -Algorithm SHA256).Hash.ToLowerInvariant()
        $sumLines.Add("$hash  $($item.Name)")
        $sizeText = if ($item.Length -ge 1MB) { "$([Math]::Round($item.Length / 1MB, 2)) MB" } else { "$([Math]::Round($item.Length / 1KB, 1)) KB" }
        $hashRows.Add("| ``$($item.Name)`` | $sizeText | ``$hash`` |")
    }

    Write-Utf8File -Path $checksumPath -Content (($sumLines -join "`n") + "`n")

    $verLines = @($VersionInfo.Entries | ForEach-Object {
        $extra = if ($_.Extra) { " ($($_.Extra))" } else { "" }
        "- **$($_.Label):** ``$($_.Version)``$extra"
    })

    $installSections = New-Object System.Collections.Generic.List[string]

    $winFile = $ArtifactPaths | Where-Object { $_ -like "*Setup.exe" } | Select-Object -First 1
    if ($winFile) {
        $fn = Split-Path -Leaf $winFile
        $installSections.Add(@"
### Windows
1. Download ``$fn``.
2. Run the installer and follow the setup wizard.
"@)
    }

    $winZipFile = $ArtifactPaths | Where-Object { $_ -like "*-Win64.zip" } | Select-Object -First 1
    if ($winZipFile) {
        $fn = Split-Path -Leaf $winZipFile
        $installSections.Add(@"
### Windows (Portable Archive)
1. Download ``$fn`` and extract it to a folder.
2. Run the executable inside the extracted folder.
"@)
    }

    $apkFiles = @($ArtifactPaths | Where-Object { $_ -like "*.apk" })
    if ($apkFiles.Count -gt 0) {
        $apkList = ($apkFiles | ForEach-Object { "- ``$(Split-Path -Leaf $_)``" }) -join "`n"
        $installSections.Add(@"
### Android
$apkList

1. Download the APK file on your Android device (or Wear OS watch via ADB).
2. Open the APK file (enable **Install unknown apps** if prompted).
"@)
    }

    $chromeZip = $ArtifactPaths | Where-Object { $_ -like "*-Chrome-*.zip" } | Select-Object -First 1
    if ($chromeZip) {
        $fn = Split-Path -Leaf $chromeZip
        $installSections.Add(@"
### Chrome / Edge / Brave Extension
> Desktop Google Chrome blocks off-store ``.crx`` files, so GitHub releases ship the unpacked ``.zip`` bundle (also Chrome Web Store ready).

1. Download ``$fn`` and extract it to a permanent folder.
2. Open ``chrome://extensions`` and enable **Developer mode**.
3. Click **Load unpacked** and select the extracted folder.
"@)
    }

    $vsixFile = $ArtifactPaths | Where-Object { $_ -like "*.vsix" } | Select-Object -First 1
    if ($vsixFile) {
        $fn = Split-Path -Leaf $vsixFile
        $installSections.Add(@"
### VS Code / Antigravity Extension
1. Download ``$fn``.
2. Open Extensions -> ``...`` -> **Install from VSIX...** (or run ``code --install-extension $fn``).
"@)
    }

    $bundleZip = $ArtifactPaths | Where-Object { $_ -like "*.zip" -and $_ -notlike "*-Chrome-*.zip" -and $_ -notlike "*-Win64.zip" } | Select-Object -First 1
    if ($bundleZip) {
        $fn = Split-Path -Leaf $bundleZip
        $installSections.Add(@"
### Release Archive
1. Download ``$fn`` and extract it.
2. See ``README.md`` in the extracted archive for setup and usage instructions.
"@)
    }

    $notes = @"
# $RepoName $ReleaseTag

## Included Versions
$($verLines -join "`n")

---

## Installation

$($installSections -join "`n`n")

---

## Checksums (SHA-256)

| File | Size | SHA-256 |
|---|---|---|
$($hashRows -join "`n")
"@

    $notesPath = Join-Path $DistDir "RELEASE_NOTES.md"
    Write-Utf8File -Path $notesPath -Content ($notes.TrimEnd() + "`n")
    Write-Ok "Checksums: $checksumPath"
    Write-Ok "Release notes: $notesPath"
    return [PSCustomObject]@{ ChecksumPath = $checksumPath; NotesPath = $notesPath }
}

function Resolve-GitHubRepo {
    param([string]$ExplicitRepo)
    if (-not [string]::IsNullOrWhiteSpace($ExplicitRepo)) { return $ExplicitRepo.Trim() }
    foreach ($remoteName in @("github", "origin")) {
        $url = Invoke-QuietNative { & git -C $RepoRoot remote get-url $remoteName }
        if ($LASTEXITCODE -eq 0 -and $url) {
            $urlText = ($url | Out-String).Trim()
            if ($urlText -match 'github\.com[:/]([^/]+/[^/.]+?)(?:\.git)?$') { return $Matches[1] }
        }
    }
    $ghRepo = Invoke-QuietNative { & gh repo view --json nameWithOwner -q .nameWithOwner }
    if ($LASTEXITCODE -eq 0 -and $ghRepo) { return ($ghRepo | Out-String).Trim() }
    $global:LASTEXITCODE = 0
    return $null
}

function Invoke-GitVersionCommitAndPush {
    param([string]$TargetVersion, [string[]]$VersionFiles, [switch]$AutoApprove)
    if (-not (Get-Command git -ErrorAction SilentlyContinue)) { throw "Git CLI is not installed." }
    if (@($VersionFiles).Count -eq 0) { return }

    $changedLines = @(& git -C $RepoRoot status --porcelain -- @VersionFiles 2>$null | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    $currentBranch = (& git -C $RepoRoot rev-parse --abbrev-ref HEAD 2>$null | Out-String).Trim()
    if ([string]::IsNullOrWhiteSpace($currentBranch) -or $currentBranch -eq "HEAD") {
        throw "Repository is in detached HEAD state; switch to a branch before committing and pushing."
    }

    $remotes = @(& git -C $RepoRoot remote 2>$null | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    $primaryRemote = if ($remotes -contains "origin") { "origin" } elseif ($remotes -contains "github") { "github" } elseif (@($remotes).Count -gt 0) { $remotes[0] } else { "" }
    if ([string]::IsNullOrWhiteSpace($primaryRemote)) { throw "No git remote configured; cannot push." }

    if (@($changedLines).Count -eq 0) {
        Write-Ok "Version files have no uncommitted changes."
    }
    else {
        Write-Step "Version files ready to commit for v$TargetVersion`:"
        foreach ($line in $changedLines) { Write-Host "  $line" -ForegroundColor Gray }
        if (-not $AutoApprove) {
            $confirm = Read-Host "Commit only these version files and push '$currentBranch' to '$primaryRemote'? [Y/n]"
            if ($confirm -match '^(n|no)$') { Write-Warn "Skipped git commit & push."; return }
        }
        & git -C $RepoRoot commit --only -m "chore: bump version to $TargetVersion" -- @VersionFiles | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "git commit failed with exit code $LASTEXITCODE" }
        Write-Ok "Committed version bump ($TargetVersion) to '$currentBranch'."
    }

    Write-Step "Pushing '$currentBranch' to '$primaryRemote'..."
    & git -C $RepoRoot push $primaryRemote $currentBranch | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "git push $primaryRemote $currentBranch failed with exit code $LASTEXITCODE" }

    $primaryPushUrls = (@(& git -C $RepoRoot remote get-url --push --all $primaryRemote 2>$null) | Out-String)
    if (($remotes -contains "github") -and ($primaryRemote -ne "github") -and ($primaryPushUrls -notmatch 'github\.com')) {
        Write-Step "Also pushing '$currentBranch' to 'github' remote..."
        & git -C $RepoRoot push github $currentBranch | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "git push github $currentBranch failed with exit code $LASTEXITCODE" }
    }
    Write-Ok "Pushed '$currentBranch' successfully."
}

function Resolve-DiscussionCategory {
    param(
        [string]$GitHubRepo,
        [string]$PreferredCategory
    )

    $parts = $GitHubRepo -split '/', 2
    if ($parts.Count -ne 2) { return $null }

    $gql = 'query($owner:String!, $name:String!) { repository(owner: $owner, name: $name) { hasDiscussionsEnabled discussionCategories(first: 20) { nodes { name } } } }'
    $raw = Invoke-QuietNative { & gh api graphql -F "owner=$($parts[0])" -F "name=$($parts[1])" -f "query=$gql" }
    $ok = ($LASTEXITCODE -eq 0 -and $raw)
    $global:LASTEXITCODE = 0
    if (-not $ok) { return $null }

    try {
        $resp = ($raw | Out-String) | ConvertFrom-Json
        $repoNode = Get-Prop (Get-Prop $resp "data") "repository"
        if (-not (Get-Prop $repoNode "hasDiscussionsEnabled")) { return $null }

        $catConn = Get-Prop $repoNode "discussionCategories"
        $nodes = Get-Prop $catConn "nodes"
        $names = @($nodes | ForEach-Object { [string](Get-Prop $_ "name") } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        if ($names.Length -eq 0) { return $null }

        if (-not [string]::IsNullOrWhiteSpace($PreferredCategory)) {
            $exact = $names | Where-Object { $_ -ieq $PreferredCategory.Trim() } | Select-Object -First 1
            if ($exact) { return $exact }
            Write-Warn "Discussion category '$PreferredCategory' not found on $GitHubRepo (available: $($names -join ', '))."
            return $null
        }

        foreach ($defaultName in @("Announcements", "General")) {
            $match = $names | Where-Object { $_ -ieq $defaultName } | Select-Object -First 1
            if ($match) { return $match }
        }
        return $names[0]
    }
    catch {
        return $null
    }
}

function Invoke-GitHubReleaseUpload {
    param(
        [string]$ReleaseTag,
        [string]$GitHubRepo,
        [string]$NotesPath,
        [string[]]$UploadFiles,
        [switch]$IsDraft,
        [switch]$IsPrerelease,
        [string]$Category = "",
        [switch]$SkipDiscussion,
        [switch]$AllowOverwrite,
        [switch]$AutoApprove
    )

    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw "GitHub CLI (gh) is not installed." }
    & gh auth status 1>$null 2>$null
    if ($LASTEXITCODE -ne 0) { throw "GitHub CLI is not authenticated. Run: gh auth login" }

    $dirty = (& git -C $RepoRoot status --porcelain)
    if ($dirty) { Write-Warn "Git working tree has uncommitted changes. Make sure your release commit is pushed before publishing a non-draft tag." }

    Write-Step "Preparing GitHub Release '$ReleaseTag' on $GitHubRepo..."
    foreach ($f in $UploadFiles) { Write-Host "  - $(Split-Path -Leaf $f)" -ForegroundColor Gray }

    $existingRelease = $false
    $existingIsDraft = $false
    $existingAssetNames = @()
    $releaseJsonRaw = Invoke-QuietNative { & gh release view $ReleaseTag -R $GitHubRepo --json assets,isDraft }
    if ($LASTEXITCODE -eq 0 -and $releaseJsonRaw) {
        $existingRelease = $true
        $releaseObj = ($releaseJsonRaw | Out-String) | ConvertFrom-Json
        if ($null -ne (Get-Prop $releaseObj "isDraft")) {
            $existingIsDraft = [bool](Get-Prop $releaseObj "isDraft")
        }
        $assetsProp = Get-Prop $releaseObj "assets"
        if ($assetsProp) {
            $existingAssetNames = @($assetsProp | ForEach-Object { [string]$_.name })
        }
    }
    $global:LASTEXITCODE = 0

    $resolvedCategory = $null
    if (-not $SkipDiscussion) {
        $resolvedCategory = Resolve-DiscussionCategory -GitHubRepo $GitHubRepo -PreferredCategory $Category
        if ($resolvedCategory) {
            Write-Host "  Discussion : Enabled ($resolvedCategory)" -ForegroundColor Gray
        } else {
            Write-Host "  Discussion : Skipped (Discussions not enabled on $GitHubRepo)" -ForegroundColor DarkGray
        }
    }

    $uploadNames = @($UploadFiles | ForEach-Object { Split-Path -Leaf $_ })
    $collidingNames = @($uploadNames | Where-Object { $existingAssetNames -contains $_ })

    if ($existingRelease -and @($collidingNames).Count -gt 0 -and -not $AllowOverwrite) {
        $collisionList = $collidingNames -join ", "
        if (-not $NoPrompt -and -not $Yes -and [Environment]::UserInteractive) {
            $overwriteAnswer = Read-Host "Release '$ReleaseTag' already has: $collisionList. Overwrite existing file(s)? [Y/n]"
            if ($overwriteAnswer -notmatch '^(n|no)$') { $AllowOverwrite = $true }
            else { Write-Warn "GitHub upload cancelled (existing assets were not overwritten)."; return }
        }
        else {
            throw "Release '$ReleaseTag' already contains: $collisionList. Re-run with -Overwrite (or --overwrite) to replace them."
        }
    }

    if (-not $AutoApprove) {
        $actionLabel = if ($existingRelease) {
            if ($AllowOverwrite -and @($collidingNames).Count -gt 0) { "upload and overwrite matching assets on existing release '$ReleaseTag'" }
            else { "upload new assets to existing release '$ReleaseTag'" }
        } else { "create release '$ReleaseTag'" }
        $confirm = Read-Host "Proceed to $actionLabel in ${GitHubRepo}? [Y/n]"
        if ($confirm -notmatch '^(n|no)$') { } else { Write-Warn "GitHub upload cancelled."; return }
    }

    $releaseUrl = ""
    $releaseIsDraft = [bool]$IsDraft

    if ($existingRelease) {
        $uploadArgs = @("release", "upload", $ReleaseTag) + $UploadFiles + @("-R", $GitHubRepo)
        if ($AllowOverwrite) { $uploadArgs += "--clobber" }
        & gh @uploadArgs | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "gh release upload failed with exit code $LASTEXITCODE" }
        $editArgs = @("release", "edit", $ReleaseTag, "-R", $GitHubRepo)
        if (Test-Path $NotesPath) { $editArgs += @("--notes-file", $NotesPath) }
        if ($existingIsDraft -and -not $IsDraft) {
            $editArgs += "--draft=false"
            if ($resolvedCategory) { $editArgs += @("--discussion-category", $resolvedCategory) }
        }
        if ($editArgs.Count -gt 4) {
            & gh @editArgs | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "gh release edit failed with exit code $LASTEXITCODE" }
        }
        Write-Ok "Uploaded assets to GitHub Release $ReleaseTag ($GitHubRepo)."
    }
    else {
        if ($IsDraft -and $resolvedCategory) {
            $notesBody = if (Test-Path $NotesPath) { [System.IO.File]::ReadAllText($NotesPath) } else { "" }
            $payloadJson = ([ordered]@{
                tag_name                 = $ReleaseTag
                name                     = "$RepoName $ReleaseTag"
                body                     = $notesBody
                draft                    = $true
                prerelease               = [bool]$IsPrerelease
                discussion_category_name = $resolvedCategory
            } | ConvertTo-Json -Depth 5)
            $tmpPayload = Join-Path $env:TEMP ("gh-release-payload-" + [guid]::NewGuid().ToString("N") + ".json")
            Write-Utf8File -Path $tmpPayload -Content $payloadJson
            try {
                $apiOut = & gh api "repos/$GitHubRepo/releases" -X POST --input $tmpPayload 2>&1
                $apiExit = $LASTEXITCODE
            }
            finally {
                Remove-Item -Path $tmpPayload -Force -ErrorAction SilentlyContinue
            }

            if ($apiExit -eq 0) {
                $apiObj = ($apiOut | Out-String) | ConvertFrom-Json
                if (Get-Prop $apiObj "html_url") { $releaseUrl = [string](Get-Prop $apiObj "html_url") }
                & gh release upload $ReleaseTag @UploadFiles -R $GitHubRepo --clobber | Out-Host
                if ($LASTEXITCODE -ne 0) { throw "gh release upload failed with exit code $LASTEXITCODE" }
                Write-Ok "Created Draft Release $ReleaseTag on $GitHubRepo (with discussion_category_name='$resolvedCategory')."
            }
            else {
                $apiMsg = ($apiOut | Out-String).Trim()
                if ($apiMsg -match '422|discussion') {
                    Write-Warn "GitHub REST API rejected discussion_category_name while draft=true; creating draft and attaching discussion on publish."
                    $ghArgs = @("release", "create", $ReleaseTag) + $UploadFiles + @("-R", $GitHubRepo, "--title", "$RepoName $ReleaseTag", "--notes-file", $NotesPath, "--draft")
                    if ($IsPrerelease) { $ghArgs += "--prerelease" }
                    $createLines = @(& gh @ghArgs)
                    $createExit = $LASTEXITCODE
                    foreach ($line in $createLines) { Write-Host $line }
                    if ($createExit -ne 0) { throw "gh release create failed with exit code $createExit" }
                    if (($createLines | Out-String) -match '(https://github\.com/\S+)') { $releaseUrl = $Matches[1].Trim() }
                    Write-Ok "Created Draft Release $ReleaseTag on $GitHubRepo."
                }
                else {
                    throw "GitHub API release create failed: $apiMsg"
                }
            }
        }
        else {
            $ghArgs = @("release", "create", $ReleaseTag) + $UploadFiles + @("-R", $GitHubRepo, "--title", "$RepoName $ReleaseTag", "--notes-file", $NotesPath)
            if ($IsDraft) { $ghArgs += "--draft" }
            if ($IsPrerelease) { $ghArgs += "--prerelease" }
            if ($resolvedCategory) { $ghArgs += @("--discussion-category", $resolvedCategory) }
            $createLines = @(& gh @ghArgs)
            $createExit = $LASTEXITCODE
            foreach ($line in $createLines) { Write-Host $line }
            if ($createExit -ne 0) { throw "gh release create failed with exit code $createExit" }
            $urlMatch = ($createLines | Out-String) -match '(https://github\.com/\S+)'
            if ($urlMatch) { $releaseUrl = $Matches[1].Trim() }
            Write-Ok "Created GitHub Release $ReleaseTag on $GitHubRepo."
        }
    }

    $viewJsonRaw = Invoke-QuietNative { & gh release view $ReleaseTag -R $GitHubRepo --json url,isDraft }
    if ($LASTEXITCODE -eq 0 -and $viewJsonRaw) {
        $viewObj = ($viewJsonRaw | Out-String) | ConvertFrom-Json
        if (Get-Prop $viewObj "url") { $releaseUrl = [string](Get-Prop $viewObj "url") }
        if ($null -ne (Get-Prop $viewObj "isDraft")) { $releaseIsDraft = [bool](Get-Prop $viewObj "isDraft") }
    }
    $global:LASTEXITCODE = 0

    if ([string]::IsNullOrWhiteSpace($releaseUrl)) {
        $releaseUrl = "https://github.com/$GitHubRepo/releases/tag/$ReleaseTag"
    }
    Write-Host ""
    if ($releaseIsDraft) {
        Write-Host "Release URL (Draft - open to review):" -ForegroundColor Yellow
        Write-Host "  $releaseUrl" -ForegroundColor White

        if ($resolvedCategory -and -not $NoPrompt -and [Environment]::UserInteractive) {
            Write-Host ""
            $publishNow = Read-Host "After reviewing the draft link, publish now WITH Discussion ('$resolvedCategory') enabled? [Y/n]"
            if ($publishNow -notmatch '^(n|no)$') {
                & gh release edit $ReleaseTag -R $GitHubRepo --draft=false --discussion-category $resolvedCategory | Out-Host
                if ($LASTEXITCODE -ne 0) { throw "gh release edit failed while publishing with discussion." }
                $viewPublishedRaw = Invoke-QuietNative { & gh release view $ReleaseTag -R $GitHubRepo --json url,isDraft }
                if ($LASTEXITCODE -eq 0 -and $viewPublishedRaw) {
                    $pubObj = ($viewPublishedRaw | Out-String) | ConvertFrom-Json
                    if (Get-Prop $pubObj "url") { $releaseUrl = [string](Get-Prop $pubObj "url") }
                }
                $global:LASTEXITCODE = 0
                Write-Ok "Published release $ReleaseTag with Discussion ($resolvedCategory) enabled!"
                Write-Host "Release URL:" -ForegroundColor Cyan
                Write-Host "  $releaseUrl" -ForegroundColor White
            }
            else {
                Write-Host "  Left as Draft. To publish later with Discussion enabled:" -ForegroundColor DarkGray
                Write-Host "  gh release edit $ReleaseTag -R $GitHubRepo --draft=false --discussion-category `"$resolvedCategory`"" -ForegroundColor Gray
            }
        }
    } else {
        Write-Host "Release URL:" -ForegroundColor Cyan
        Write-Host "  $releaseUrl" -ForegroundColor White
    }
}

# ==============================================================================
# Main Execution
# ==============================================================================
$targets = Discover-RepoTargets
$hasAnyTarget = ($targets.Windows.Count + $targets.Android.Count + $targets.Chrome.Count + $targets.VSCode.Count + $targets.Web.Count + $targets.Unity.Count + $targets.Godot.Count + $targets.Bundle.Count) -gt 0
if (-not $hasAnyTarget) {
    Write-Warn "No buildable release targets detected in $RepoName."
    return
}

$verInfo = Get-RepoVersionInfo -Targets $targets
$didBumpVersion = $false

if (-not [string]::IsNullOrWhiteSpace($Version)) {
    Set-RepoVersions -Targets $targets -NewVersion $Version
    $verInfo = Get-RepoVersionInfo -Targets $targets
    $didBumpVersion = $true
}
elseif (-not $NoPrompt -and -not $SkipBuild -and [Environment]::UserInteractive) {
    Write-Host "Current component versions in $RepoName`:" -ForegroundColor Cyan
    foreach ($e in $verInfo.Entries) {
        $extra = if ($e.Extra) { " ($($e.Extra))" } else { "" }
        Write-Host ("  {0,-18} : {1}{2}" -f $e.Label, $e.Version, $extra) -ForegroundColor Gray
    }

    $parsed = @($verInfo.Distinct | Where-Object { $_ -match '^\d+\.\d+(\.\d+){0,2}$' } | ForEach-Object { [version]$_ } | Sort-Object -Descending)
    $highest = if ($parsed.Length -gt 0) { $parsed[0].ToString() } else { $verInfo.Primary }

    if ($verInfo.VersionsDiff) {
        Write-Warn "Component versions do not match!"
        $unifyAnswer = Read-Host "Unify all components to one version before building? [Y/n]"
        if ($unifyAnswer -notmatch '^(n|no)$') {
            $inputVer = Read-Host "Enter unified version (default: $highest)"
            $targetVer = if ([string]::IsNullOrWhiteSpace($inputVer)) { $highest } else { $inputVer.Trim() }
            Set-RepoVersions -Targets $targets -NewVersion $targetVer
            $verInfo = Get-RepoVersionInfo -Targets $targets
            $didBumpVersion = $true
        }
    }
    else {
        $inputVer = Read-Host "All components are at $($verInfo.Primary). Enter new version to bump/unify (or press Enter to keep $($verInfo.Primary))"
        if (-not [string]::IsNullOrWhiteSpace($inputVer)) {
            Set-RepoVersions -Targets $targets -NewVersion $inputVer.Trim()
            $verInfo = Get-RepoVersionInfo -Targets $targets
            $didBumpVersion = $true
        }
    }
}

if ([string]::IsNullOrWhiteSpace($Tag)) { $Tag = $verInfo.Primary }

[string[]]$selectedTargets = if ($Only -contains "All") {
    @("Windows", "Android", "Chrome", "VSCode", "Web", "Unity", "Godot", "Bundle")
} else {
    @($Only | Select-Object -Unique)
}
$isFullPackage = ($Only -contains "All")

Write-Host "`n$RepoName Release Packager" -ForegroundColor White
Write-Host "  Target Tag : $Tag" -ForegroundColor Gray
Write-Host "  Output Dir : $OutputDir" -ForegroundColor Gray

if (Test-Path $OutputDir) {
    if ($isFullPackage) {
        Get-ChildItem -Path $OutputDir -File | Where-Object {
            $_.Name -like "*-Setup.exe" -or $_.Name -like "*.apk" -or $_.Name -like "*.zip" -or $_.Name -like "*.crx" -or $_.Name -like "*.vsix" -or $_.Name -in @("SHA256SUMS.txt", "RELEASE_NOTES.md")
        } | Remove-Item -Force
    }
}
else {
    New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
}

$builtThisRun = New-Object System.Collections.Generic.List[string]

if ($selectedTargets -contains "Windows") {
    foreach ($w in $targets.Windows) {
        $wVer = ($verInfo.Entries | Where-Object { $_.Type -eq "Windows" } | Select-Object -First 1).Version
        $builtThisRun.Add((Build-WindowsTarget -Target $w -DistDir $OutputDir -TargetVersion $wVer -UseExisting:$SkipBuild -ForceNative:$RebuildNative))
    }
}
if ($selectedTargets -contains "Android") {
    foreach ($a in $targets.Android) {
        $aVer = ($verInfo.Entries | Where-Object { $_.Type -eq "Android" } | Select-Object -First 1).Version
        $wVerEntry = $verInfo.Entries | Where-Object { $_.Type -eq "AndroidWear" } | Select-Object -First 1
        $wVer = if ($wVerEntry) { $wVerEntry.Version } else { $aVer }
        foreach ($aa in @(Build-AndroidTarget -Target $a -DistDir $OutputDir -AndroidVersion $aVer -WearVersion $wVer -UseExisting:$SkipBuild -ForceNative:$RebuildNative)) {
            if ($aa) { $builtThisRun.Add($aa) }
        }
    }
}
if ($selectedTargets -contains "Unity") {
    foreach ($u in $targets.Unity) {
        $uVer = ($verInfo.Entries | Where-Object { $_.Type -eq "Unity" } | Select-Object -First 1).Version
        foreach ($ua in @(Build-UnityTarget -Target $u -DistDir $OutputDir -UnityVersion $uVer -UseExisting:$SkipBuild)) {
            if ($ua) { $builtThisRun.Add($ua) }
        }
    }
}
if ($selectedTargets -contains "Godot") {
    foreach ($g in $targets.Godot) {
        $gVer = ($verInfo.Entries | Where-Object { $_.Type -eq "Godot" } | Select-Object -First 1).Version
        $builtThisRun.Add((Build-GodotTarget -Target $g -DistDir $OutputDir -GodotVersion $gVer -UseExisting:$SkipBuild))
    }
}
if ($selectedTargets -contains "Chrome") {
    foreach ($c in $targets.Chrome) {
        $cVer = ($verInfo.Entries | Where-Object { $_.Type -eq "Chrome" } | Select-Object -First 1).Version
        foreach ($ca in @(Build-ChromeTarget -Target $c -DistDir $OutputDir -ChromeVersion $cVer -CreateCrx:$PackCrx)) {
            if ($ca) { $builtThisRun.Add($ca) }
        }
    }
}
if ($selectedTargets -contains "VSCode") {
    foreach ($vsc in $targets.VSCode) {
        $vVer = ($verInfo.Entries | Where-Object { $_.Type -eq "VSCode" } | Select-Object -First 1).Version
        $builtThisRun.Add((Build-VSCodeTarget -Target $vsc -DistDir $OutputDir -VSCodeVersion $vVer -UseExisting:$SkipBuild))
    }
}
if ($selectedTargets -contains "Web") {
    foreach ($web in $targets.Web) {
        $webVer = ($verInfo.Entries | Where-Object { $_.Type -eq "Web" } | Select-Object -First 1).Version
        $builtThisRun.Add((Build-WebTarget -Target $web -DistDir $OutputDir -WebVersion $webVer -UseExisting:$SkipBuild))
    }
}
if ($selectedTargets -contains "Bundle") {
    foreach ($b in $targets.Bundle) {
        $bVer = ($verInfo.Entries | Where-Object { $_.Type -eq "Bundle" } | Select-Object -First 1).Version
        $builtThisRun.Add((Build-BundleTarget -Target $b -DistDir $OutputDir -BundleVersion $bVer -UseExisting:$SkipBuild))
    }
}

if ($builtThisRun.Count -eq 0) {
    Write-Warn "No matching targets selected for -Only $($selectedTargets -join ', ')."
    return
}

$allDistArtifacts = @(
    Get-ChildItem -Path $OutputDir -File |
        Where-Object { $_.Name -like "*-Setup.exe" -or $_.Name -like "*.apk" -or $_.Name -like "*.zip" -or $_.Name -like "*.crx" -or $_.Name -like "*.vsix" } |
        Sort-Object Name |
        ForEach-Object { $_.FullName }
)

$meta = Write-ChecksumsAndNotes -DistDir $OutputDir -ReleaseTag $Tag -VersionInfo $verInfo -ArtifactPaths $allDistArtifacts
$uploadAssets = @($builtThisRun.ToArray()) + @($meta.ChecksumPath)

Write-Host "`nPackaged release artifacts in $OutputDir`:" -ForegroundColor Green
foreach ($f in $uploadAssets) { Write-Host "  * $(Split-Path -Leaf $f)" -ForegroundColor White }

if ($CommitAndPush) {
    Invoke-GitVersionCommitAndPush -TargetVersion $verInfo.Primary -VersionFiles $verInfo.VersionFiles -AutoApprove:($Yes -or $NoPrompt)
}
elseif ($didBumpVersion -and -not $NoPrompt -and [Environment]::UserInteractive) {
    Invoke-GitVersionCommitAndPush -TargetVersion $verInfo.Primary -VersionFiles $verInfo.VersionFiles -AutoApprove:$false
}

$resolvedRepo = Resolve-GitHubRepo -ExplicitRepo $Repo

if ($Upload) {
    if (-not $resolvedRepo) { throw "Could not determine GitHub repository. Pass -Repo owner/name." }
    Invoke-GitHubReleaseUpload -ReleaseTag $Tag -GitHubRepo $resolvedRepo -NotesPath $meta.NotesPath -UploadFiles $uploadAssets -IsDraft:$Draft -IsPrerelease:$Prerelease -Category $DiscussionCategory -SkipDiscussion:$NoDiscussion -AllowOverwrite:$Overwrite -AutoApprove:($Yes -or $NoPrompt)
}
elseif (-not $NoPrompt -and [Environment]::UserInteractive -and $resolvedRepo) {
    Write-Host ""
    $askUpload = Read-Host "Publish Release '$Tag' to GitHub ($resolvedRepo) now? [Y/n] (or 'd' for Draft)"
    if ($askUpload -notmatch '^(n|no)$') {
        $useDraft = [bool]$Draft -or ($askUpload -match '^(d|draft)$')
        Invoke-GitHubReleaseUpload -ReleaseTag $Tag -GitHubRepo $resolvedRepo -NotesPath $meta.NotesPath -UploadFiles $uploadAssets -IsDraft:$useDraft -IsPrerelease:$Prerelease -Category $DiscussionCategory -SkipDiscussion:$NoDiscussion -AllowOverwrite:$Overwrite -AutoApprove:$true
    }
    else {
        Write-Host "`nTo upload later without rebuilding:" -ForegroundColor Cyan
        Write-Host "  .\.package.ps1 -SkipBuild -Upload -Draft" -ForegroundColor White
        Write-Host "  .\.package.ps1 -SkipBuild -Upload -Overwrite" -ForegroundColor White
    }
}
elseif ($resolvedRepo) {
    Write-Host "`nTo upload to GitHub later without rebuilding:" -ForegroundColor Cyan
    Write-Host "  .\.package.ps1 -SkipBuild -Upload -Draft" -ForegroundColor White
    Write-Host "  .\.package.ps1 -SkipBuild -Upload -Overwrite" -ForegroundColor White
}
$global:LASTEXITCODE = 0
exit 0
