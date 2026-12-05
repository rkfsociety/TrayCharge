[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$RemoteName,

    [Parameter(Mandatory = $true)]
    [string]$RemoteMainSha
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

function Get-NextVersion {
    param(
        [Parameter(Mandatory = $true)][version]$CurrentVersion,
        [Parameter(Mandatory = $true)][ValidateSet('major', 'minor', 'patch')][string]$Bump
    )

    switch ($Bump) {
        'major' { return "$($CurrentVersion.Major + 1).0.0" }
        'minor' { return "$($CurrentVersion.Major).$($CurrentVersion.Minor + 1).0" }
        default { return "$($CurrentVersion.Major).$($CurrentVersion.Minor).$($CurrentVersion.Build + 1)" }
    }
}

try {
    $propsPath = 'Directory.Build.props'
    if (@(Invoke-Git status --porcelain -- $propsPath).Count -gt 0) {
        throw "$propsPath has local changes. Preserve or commit them before retrying the push; the version hook will not overwrite them."
    }

    if (@(Invoke-Git diff --cached --name-only).Count -gt 0) {
        throw 'The index contains staged changes. Commit them before retrying the push so the version hook cannot include unrelated staged work.'
    }

    [xml]$props = [System.IO.File]::ReadAllText($propsPath)
    $versionNodes = @($props.SelectNodes('/Project/PropertyGroup/Version'))
    if ($versionNodes.Count -ne 1) {
        throw 'Directory.Build.props must contain exactly one three-part <Version> value.'
    }

    $projectVersionText = $versionNodes[0].InnerText.Trim()
    if ($projectVersionText -notmatch '^\d+\.\d+\.\d+$') {
        throw "Directory.Build.props contains invalid release version '$projectVersionText'; expected MAJOR.MINOR.PATCH."
    }
    $projectVersion = [version]::Parse($projectVersionText)

    $remoteMainVersion = $null
    if ($RemoteMainSha -notmatch '^0+$') {
        Invoke-Git merge-base --is-ancestor $RemoteMainSha HEAD | Out-Null
        [xml]$remoteMainProps = (Invoke-Git show "${RemoteMainSha}:$propsPath") -join "`n"
        $remoteVersionNodes = @($remoteMainProps.SelectNodes('/Project/PropertyGroup/Version'))
        if ($remoteVersionNodes.Count -ne 1 -or $remoteVersionNodes[0].InnerText.Trim() -notmatch '^\d+\.\d+\.\d+$') {
            throw "The version in remote main's $propsPath is missing or invalid."
        }
        $remoteMainVersion = [version]::Parse($remoteVersionNodes[0].InnerText.Trim())
        if ($projectVersion -lt $remoteMainVersion) {
            throw "Project version $projectVersionText is below the version on remote main ($remoteMainVersion). Update Directory.Build.props before pushing."
        }
    }

    $remoteTagRows = @(Invoke-Git ls-remote --refs $RemoteName 'refs/tags/v*')
    $remoteTags = @(
        foreach ($row in $remoteTagRows) {
            if ($row -match '^([0-9a-f]+)\s+refs/tags/(v\d+\.\d+\.\d+)$') {
                [pscustomobject]@{
                    Commit = $Matches[1]
                    Name = $Matches[2]
                    Version = [version]::Parse($Matches[2].Substring(1))
                }
            }
        }
    )

    if ($remoteTags.Count -eq 0) {
        Write-Host 'No stable version tag exists on the remote; version check passed.'
        exit 0
    }

    $latestTag = $remoteTags | Sort-Object Version -Descending | Select-Object -First 1
    if ($projectVersion -gt $latestTag.Version) {
        Write-Host "Project version $projectVersionText is above $($latestTag.Name); version check passed."
        exit 0
    }
    if ($projectVersion -lt $latestTag.Version) {
        throw "Project version $projectVersionText is below remote release $($latestTag.Name). Update Directory.Build.props before pushing."
    }

    $bumpBase = $latestTag.Name
    $bumpBaseVersion = $latestTag.Version
    if ($projectVersion -gt $latestTag.Version) {
        if ($null -ne $remoteMainVersion -and $projectVersion -eq $remoteMainVersion) {
            $bumpBase = $RemoteMainSha
            $bumpBaseVersion = $projectVersion
        }
        else {
            Write-Host "Project version $projectVersionText is raised above $($latestTag.Name); version check passed."
            exit 0
        }
    }
    elseif ($null -ne $remoteMainVersion -and $projectVersion -eq $remoteMainVersion) {
        $bumpBase = $RemoteMainSha
        $bumpBaseVersion = $projectVersion
    }

    if ($bumpBase -eq $latestTag.Name) {
        $latestTagRef = "refs/tags/$($latestTag.Name)"
        Invoke-Git fetch --no-tags $RemoteName ("{0}:{0}" -f $latestTagRef) | Out-Host
        Invoke-Git merge-base --is-ancestor $latestTag.Name HEAD | Out-Null
    }
    $pendingRange = "$bumpBase..HEAD"
    $pendingCommits = @(Invoke-Git rev-list $pendingRange)
    if ($pendingCommits.Count -eq 0) {
        Write-Host "Project version $projectVersionText covers all commits being pushed."
        exit 0
    }

    $subjects = @(Invoke-Git log --format=%s $pendingRange)
    $bodies = @(Invoke-Git log --format=%b $pendingRange)
    $isBreaking = (
        (@($subjects | Where-Object { $_ -match '^[A-Za-z][A-Za-z0-9-]*(?:\([^)]+\))?!:' }).Count -gt 0) -or
        (@($bodies | Where-Object { $_ -match '(?im)^\s*BREAKING CHANGE:' }).Count -gt 0)
    )
    $hasFeature = @($subjects | Where-Object { $_ -match '^feat(?:\([^)]+\))?:' }).Count -gt 0
    $bump = if ($isBreaking) { 'major' } elseif ($hasFeature) { 'minor' } else { 'patch' }
    $nextVersion = Get-NextVersion -CurrentVersion $bumpBaseVersion -Bump $bump
    $propsContent = [System.IO.File]::ReadAllText($propsPath)
    $updatedProps = [regex]::Replace(
        $propsContent,
        '<Version>\d+\.\d+\.\d+</Version>',
        "<Version>$nextVersion</Version>",
        1
    )
    [System.IO.File]::WriteAllText($propsPath, $updatedProps, [System.Text.UTF8Encoding]::new($false))

    Invoke-Git add -- $propsPath | Out-Null
    Invoke-Git diff --cached --check | Out-Host
    Invoke-Git commit -m "chore(release): v$nextVersion" | Out-Host

    Write-Host "Raised project version to $nextVersion in a new commit. The current push was stopped; run git push again to send the version commit and pending changes." -ForegroundColor Yellow
    exit 1
}
catch {
    Write-Host "pre-push version check failed: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
