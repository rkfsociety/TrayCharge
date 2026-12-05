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

function Get-CommitMessage {
    param([Parameter(Mandatory = $true)][string]$Commit)

    $subject = (Invoke-Git show -s '--format=%s' $Commit) -join "`n"
    $body = (Invoke-Git show -s '--format=%b' $Commit) -join "`n"
    return [pscustomobject]@{
        Subject = $subject.Trim()
        Body    = $body
    }
}

function Get-VersionBump {
    param([Parameter(Mandatory = $true)][object[]]$Messages)

    $breaking = $false
    $feature = $false
    foreach ($message in $Messages) {
        if ($message.Subject -match '^[A-Za-z][A-Za-z0-9-]*(?:\([^)]+\))?!:' -or
            $message.Body -match '(?im)^\s*BREAKING CHANGE:') {
            $breaking = $true
        }
        if ($message.Subject -match '^feat(?:\([^)]+\))?:') {
            $feature = $true
        }
    }

    if ($breaking) { return 'major' }
    if ($feature) { return 'minor' }
    return 'patch'
}

function Get-NextVersion {
    param(
        [Parameter(Mandatory = $true)][string]$CurrentVersion,
        [Parameter(Mandatory = $true)][string]$Bump
    )

    $version = [version]::Parse($CurrentVersion)
    switch ($Bump) {
        'major' { return "$($version.Major + 1).0.0" }
        'minor' { return "$($version.Major).$($version.Minor + 1).0" }
        default { return "$($version.Major).$($version.Minor).$($version.Build + 1)" }
    }
}

function Invoke-Prepare {
    $propsPath = 'Directory.Build.props'
    $propsContent = [System.IO.File]::ReadAllText($propsPath)
    $versionMatches = [regex]::Matches($propsContent, '<Version>(?<version>\d+\.\d+\.\d+)</Version>')
    if ($versionMatches.Count -ne 1) {
        throw 'Directory.Build.props must contain exactly one three-part <Version> value.'
    }
    $currentVersion = $versionMatches[0].Groups['version'].Value
    $nextVersion = $currentVersion

    $versionTags = @(Get-VersionTagList)
    $latestTag = $null
    if ($versionTags.Count -gt 0) {
        $latestTag = $versionTags |
            Sort-Object { [version]::Parse($_.Substring(1)) } -Descending |
            Select-Object -First 1
    }

    $commitsAfterTag = @()
    if ($latestTag) {
        $commitsAfterTag = @(
            Invoke-Git rev-list "$latestTag..HEAD" |
                Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
        )
    }

    if (-not $latestTag) {
        Write-Host "No version tag exists yet; using the initial version $currentVersion."
    }
    elseif ($commitsAfterTag.Count -gt 0) {
        $pendingVersionCommit = $null
        foreach ($commit in $commitsAfterTag) {
            $message = Get-CommitMessage -Commit $commit
            if ($message.Subject -eq "chore(release): v$currentVersion") {
                $pendingVersionCommit = $commit
                break
            }
        }

        $sourceCommits = $commitsAfterTag
        if ($pendingVersionCommit) {
            $sourceCommits = @(
                Invoke-Git rev-list "$pendingVersionCommit..HEAD" |
                    Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
            )
        }

        if ($sourceCommits.Count -gt 0) {
            $messages = @(
                foreach ($commit in $sourceCommits) {
                    Get-CommitMessage -Commit $commit
                }
            )
            $bump = Get-VersionBump -Messages $messages
            $nextVersion = Get-NextVersion -CurrentVersion $currentVersion -Bump $bump
            Write-Host "Changes since $latestTag require a $bump version bump: $currentVersion -> $nextVersion."
        }
        else {
            Write-Host "Found an unfinished release commit; resuming version $currentVersion."
        }
    }

    $releaseTag = "v$nextVersion"
    $tagExists = @(Invoke-Git tag --list $releaseTag).Count -gt 0

    if ($DryRun) {
        Write-Host "Dry run: version=$nextVersion tag=$releaseTag createTag=$(-not $tagExists)"
        return
    }

    if ($nextVersion -ne $currentVersion) {
        $updatedProps = [regex]::Replace(
            $propsContent,
            '<Version>\d+\.\d+\.\d+</Version>',
            "<Version>$nextVersion</Version>",
            1
        )
        [System.IO.File]::WriteAllText(
            $propsPath,
            $updatedProps,
            [System.Text.UTF8Encoding]::new($false)
        )

        Invoke-Git config user.name 'github-actions[bot]' | Out-Null
        Invoke-Git config user.email '41898282+github-actions[bot]@users.noreply.github.com' | Out-Null
        Invoke-Git add -- $propsPath | Out-Null
        Invoke-Git diff --cached --check | Out-Null
        Invoke-Git commit -m "chore(release): v$nextVersion" | Out-Host
        Invoke-Git push origin 'HEAD:main' | Out-Host
    }

    if (-not $tagExists) {
        Invoke-Git tag --annotate $releaseTag --message "Release $releaseTag" | Out-Null
        Invoke-Git push origin "refs/tags/$releaseTag" | Out-Host
    }

    $publish = -not (Get-ReleaseAssetExists -Tag $releaseTag)
    Set-ActionOutput -Name 'version' -Value $nextVersion
    Set-ActionOutput -Name 'tag' -Value $releaseTag
    Set-ActionOutput -Name 'publish' -Value $publish.ToString().ToLowerInvariant()
    Write-Host "Prepared $releaseTag; publish=$($publish.ToString().ToLowerInvariant())."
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
