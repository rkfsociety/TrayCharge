[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [ValidateSet('prepare', 'cleanup')]
    [string]$Mode,

    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

function Invoke-Git {
    param([Parameter(ValueFromRemainingArguments = $true)][string[]]$GitArgs)

    $output = & git @GitArgs
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        throw "git $($GitArgs -join ' ') failed with exit code $exitCode"
    }

    return $output
}

function Invoke-Gh {
    param([Parameter(ValueFromRemainingArguments = $true)][string[]]$GhArgs)

    $output = & gh @GhArgs
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        throw "gh $($GhArgs -join ' ') failed with exit code $exitCode"
    }

    return $output
}

function Get-VersionTagList {
    return @(
        Invoke-Git tag --list 'v*' |
            Where-Object { $_ -match '^v\d+\.\d+\.\d+$' }
    )
}

function Set-ActionOutput {
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [Parameter(Mandatory = $true)][string]$Value
    )

    if (-not [string]::IsNullOrWhiteSpace($env:GITHUB_OUTPUT)) {
        Add-Content -LiteralPath $env:GITHUB_OUTPUT -Value "$Name=$Value" -Encoding utf8
    }
}

function Get-ReleaseRows {
    $json = Invoke-Gh release list --repo $env:GITHUB_REPOSITORY --limit 1000 --json tagName
    $text = ($json -join "`n")
    if ([string]::IsNullOrWhiteSpace($text)) {
        return @()
    }

    return @($text | ConvertFrom-Json)
}

function Get-ReleaseAssetExists {
    param([Parameter(Mandatory = $true)][string]$Tag)

    $releaseRows = @(Get-ReleaseRows)
    $releaseExists = @($releaseRows | Where-Object { $_.tagName -eq $Tag }).Count -gt 0
    if (-not $releaseExists) {
        return $false
    }

    $json = Invoke-Gh release view $Tag --repo $env:GITHUB_REPOSITORY --json assets
    $text = ($json -join "`n")
    $release = $text | ConvertFrom-Json
    return @($release.assets | Where-Object { $_.name -eq 'TrayCharge.exe' }).Count -gt 0
}

function Invoke-Prepare {
    $propsPath = 'Directory.Build.props'
    [xml]$props = [System.IO.File]::ReadAllText($propsPath)
    $versionNodes = @($props.SelectNodes('/Project/PropertyGroup/Version'))
    if ($versionNodes.Count -ne 1) {
        throw 'Directory.Build.props must contain exactly one three-part <Version> value.'
    }
    $version = $versionNodes[0].InnerText.Trim()
    if ($version -notmatch '^\d+\.\d+\.\d+$') {
        throw "Directory.Build.props contains invalid release version '$version'; expected MAJOR.MINOR.PATCH."
    }

    $releaseTag = "v$version"
    $tagExists = @(Invoke-Git tag --list $releaseTag).Count -gt 0
    $headCommit = (Invoke-Git rev-parse HEAD).Trim()
    if ($tagExists) {
        $tagCommit = (Invoke-Git rev-parse "$releaseTag^{commit}").Trim()
        if ($tagCommit -ne $headCommit) {
            throw "Version $version is already tagged at another commit. Increase <Version> in Directory.Build.props before releasing new changes."
        }
    }

    if ($DryRun) {
        Write-Host "Dry run: version=$version tag=$releaseTag createTag=$(-not $tagExists)"
        return
    }

    if (-not $tagExists) {
        Invoke-Git config user.name 'github-actions[bot]' | Out-Null
        Invoke-Git config user.email '41898282+github-actions[bot]@users.noreply.github.com' | Out-Null
        Invoke-Git tag --annotate $releaseTag --message "Release $releaseTag" | Out-Null
        Invoke-Git push origin "refs/tags/$releaseTag" | Out-Host
    }

    $publish = -not (Get-ReleaseAssetExists -Tag $releaseTag)
    Set-ActionOutput -Name 'version' -Value $version
    Set-ActionOutput -Name 'tag' -Value $releaseTag
    Set-ActionOutput -Name 'publish' -Value $publish.ToString().ToLowerInvariant()
    Write-Host "Using project version $version; publish=$($publish.ToString().ToLowerInvariant())."
}

function Invoke-Cleanup {
    if ($env:RELEASE_TAG -notmatch '^v\d+\.\d+\.\d+$') {
        throw 'RELEASE_TAG must be a stable vMAJOR.MINOR.PATCH tag.'
    }
    if ([string]::IsNullOrWhiteSpace($env:GITHUB_REPOSITORY)) {
        throw 'GITHUB_REPOSITORY is not set.'
    }

    $remoteTag = Invoke-Git ls-remote origin "refs/tags/$env:RELEASE_TAG"
    if (@($remoteTag).Count -eq 0) {
        throw "Current release tag $env:RELEASE_TAG is not on origin; refusing to delete older tags."
    }
    if (-not (Get-ReleaseAssetExists -Tag $env:RELEASE_TAG)) {
        throw "Current release $env:RELEASE_TAG has no TrayCharge.exe; refusing to prune older releases."
    }

    $releaseRows = @(Get-ReleaseRows)
    foreach ($release in $releaseRows) {
        $oldTag = [string]$release.tagName
        if ($oldTag -match '^v\d+\.\d+\.\d+$' -and $oldTag -ne $env:RELEASE_TAG) {
            Write-Host "Deleting older release $oldTag."
            Invoke-Gh release delete $oldTag --repo $env:GITHUB_REPOSITORY --yes | Out-Host
        }
    }

    Invoke-Git fetch --tags origin | Out-Host
    $oldTags = @(
        Get-VersionTagList |
            Where-Object { $_ -ne $env:RELEASE_TAG }
    )
    foreach ($oldTag in $oldTags) {
        Write-Host "Deleting older tag $oldTag."
        Invoke-Git push origin --delete $oldTag | Out-Host
        Invoke-Git tag --delete $oldTag | Out-Null
    }
}

if ($Mode -eq 'prepare') {
    Invoke-Prepare
}
else {
    Invoke-Cleanup
}
