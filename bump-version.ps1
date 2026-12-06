param(
    [ValidateSet('patch', 'minor', 'major')]
    [string]$Part = 'patch',
    [string]$Set = ''
)

$versionFile = Join-Path $PSScriptRoot 'VERSION'
if (-not (Test-Path $versionFile)) {
    throw "VERSION file not found: $versionFile"
}

$oldVersion = (Get-Content -Path $versionFile -Raw).Trim()

if (-not [string]::IsNullOrWhiteSpace($Set)) {
    $trimmedSet = $Set.Trim().TrimStart('v', 'V')
    if ($trimmedSet -notmatch '^\d+\.\d+\.\d+$') {
        throw "Version must match X.Y.Z format (got '$Set')"
    }
    $newVersion = $trimmedSet
}
else {
    if ($oldVersion -notmatch '^(\d+)\.(\d+)\.(\d+)$') {
        throw "Current VERSION must match X.Y.Z format (got '$oldVersion')"
    }
    [int]$major = $Matches[1]
    [int]$minor = $Matches[2]
    [int]$patch = $Matches[3]

    switch ($Part) {
        'major' { $major++; $minor = 0; $patch = 0 }
        'minor' { $minor++; $patch = 0 }
        default { $patch++ }
    }
    $newVersion = "$major.$minor.$patch"
}

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($versionFile, "$newVersion`n", $utf8NoBom)

Write-Output "Niobe version bumped: v$oldVersion -> v$newVersion"
