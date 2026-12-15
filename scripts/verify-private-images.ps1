# Run on the production Windows host. Never emit raw CLI output, configuration,
# media identifiers or paths. This workflow cannot invoke legacy blob cleanup.
$ErrorActionPreference = 'Stop'
$stage = 'deployment check'
function Get-HexDigest([byte[]]$Data) {
    $hash = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($hash.ComputeHash($Data)).Replace('-', '').ToLowerInvariant() }
    finally { $hash.Dispose() }
}
function Assert-RegularItem($Item) {
    if ($Item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected link' }
}

try {
    if ($env:GITHUB_REF -ne 'refs/heads/main') { throw 'Unexpected ref' }
    $root = (Resolve-Path -LiteralPath $env:API_ROOT).Path
    if ((Split-Path $root -Leaf) -ine 'ToBeClarify_API' -or
        !(Test-Path -LiteralPath "$root\ToBeClarify.Api.dll" -PathType Leaf) -or
        (Test-Path -LiteralPath "$root\app_offline.htm")) { throw 'Invalid deployment' }

    $stage = 'IIS settings'
    [xml]$iis = Get-Content -LiteralPath "$root\web.config" -Raw -Encoding UTF8
    foreach ($node in $iis.SelectNodes('//aspNetCore/environmentVariables/environmentVariable')) {
        $name = $node.GetAttribute('name')
        if ($name -in @('Media__PrivateRootPath', 'Media__RootPath', 'ConnectionStrings__DefaultConnection',
                        'ASPNETCORE_ENVIRONMENT', 'DOTNET_ENVIRONMENT')) {
            [Environment]::SetEnvironmentVariable($name, $node.GetAttribute('value'), 'Process')
        }
    }
    $stage = 'installed API verification'
    $cli = New-Object Diagnostics.ProcessStartInfo
    $cli.FileName = 'dotnet.exe'
    $cli.WorkingDirectory = $root
    $cli.Arguments = 'ToBeClarify.Api.dll --private-image-migration=verify --Logging:Console:LogLevel:ToBeClarify.Api.Services.Media.PrivateImageMigration=Information'
    $cli.UseShellExecute = $false
    $cli.CreateNoWindow = $true
    $cli.RedirectStandardOutput = $true
    $cli.RedirectStandardError = $true
    $proc = [Diagnostics.Process]::Start($cli)
    try {
        $stdout = $proc.StandardOutput.ReadToEndAsync()
        $stderr = $proc.StandardError.ReadToEndAsync()
        if (!$proc.WaitForExit(300000)) { $proc.Kill(); throw 'Timeout' }
        if ($proc.ExitCode -ne 0) {
            $details = $stderr.Result + $stdout.Result
            if ($details -match 'PrivateRootPath') { $stage = 'private storage configuration' }
            elseif ($details -match 'mismatch|Unmigrated|Incomplete private|NotFoundException') { $stage = 'file or checksum validation' }
            elseif ($details -match 'MySqlException|connection string') { $stage = 'database connection' }
            throw 'Verification failed'
        }
        $stage = 'verification totals'
        $summary = 'Private image migration verify: (guestbook|delivery) complete, ([0-9]+) images, ([0-9]+) bytes verified\.'
        $results = [regex]::Matches($stdout.Result, $summary)
        if ($results.Count -ne 2 -or $results[0].Groups[1].Value -ne 'guestbook' -or
            $results[1].Groups[1].Value -ne 'delivery') { throw 'Missing totals' }
        foreach ($result in $results) { Write-Host $result.Value }
    } finally { $proc.Dispose() }

    if ([string]::IsNullOrWhiteSpace($env:BACKUP_KEYS)) { return }
    $stage = 'backup selection'
    $keys = @($env:BACKUP_KEYS.Split(','))
    if ($keys.Count -gt 100 -or @($keys | Where-Object { $_ -cnotmatch '^[a-f0-9]{64}$' }).Count -or
        @($keys | Sort-Object -Unique).Count -ne $keys.Count) { throw 'Invalid backup selection' }

    $stage = 'private media settings'
    $environment = 'Production'
    if ($env:ASPNETCORE_ENVIRONMENT) { $environment = $env:ASPNETCORE_ENVIRONMENT }
    if ($env:DOTNET_ENVIRONMENT) { $environment = $env:DOTNET_ENVIRONMENT }
    if ($environment -notmatch '^[a-z0-9_-]+$') { throw 'Invalid environment' }
    $privateRoot = $null
    foreach ($file in @('appsettings.json', "appsettings.$environment.json", 'environment', 'appsettings.Local.json')) {
        if ($file -eq 'environment') {
            $setting = $env:Media__PrivateRootPath
        } elseif (Test-Path -LiteralPath "$root\$file" -PathType Leaf) {
            $setting = (Get-Content -LiteralPath "$root\$file" -Encoding UTF8 -Raw | ConvertFrom-Json).Media.PrivateRootPath
        } else { continue }
        if ($setting) { $privateRoot = $setting }
    }
    if (!$privateRoot -or ![IO.Path]::IsPathRooted($privateRoot)) { throw 'No private root' }

    $stage = 'backup directory'
    Add-Type -AssemblyName System.Security
    if ($env:GITHUB_RUN_ID -notmatch '^\d+$' -or $env:GITHUB_RUN_ATTEMPT -notmatch '^\d+$') { throw 'Missing run ID' }
    $parent = [Environment]::GetFolderPath('LocalApplicationData')
    if (!$parent) { throw 'Missing local profile' }
    $dest = Join-Path $parent "ToBeClarify\PrivateBackups\$env:GITHUB_RUN_ID-$env:GITHUB_RUN_ATTEMPT"
    New-Item -Path $dest -ItemType Directory | Out-Null
    $stage = 'encrypted delivery backup'
    $saved = 0
    $total = 0L
    Assert-RegularItem (Get-Item -LiteralPath $privateRoot)
    $delivery = Get-Item -LiteralPath (Join-Path $privateRoot 'delivery')
    Assert-RegularItem $delivery
    foreach ($folder in Get-ChildItem -LiteralPath $delivery.FullName -Directory) {
        if ($folder.Name -notmatch '^[a-f0-9-]{36}$') { continue }
        Assert-RegularItem $folder
        foreach ($file in Get-ChildItem -LiteralPath $folder.FullName -File -Filter '*.png') {
            $pathKey = Get-HexDigest ([Text.Encoding]::UTF8.GetBytes("delivery/$($folder.Name)/$($file.Name)"))
            if ($pathKey -notin $keys) { continue }
            Assert-RegularItem $file
            if ($file.Length -le 0 -or $file.Length -gt 12MB) { throw 'Invalid image size' }
            $bytes = [IO.File]::ReadAllBytes($file.FullName)
            if ((Get-HexDigest $bytes) -ne $file.BaseName) { throw 'Image changed' }
            $cipher = [Security.Cryptography.ProtectedData]::Protect($bytes, $null, 'CurrentUser')
            $backup = Join-Path $dest "$pathKey.dpapi"
            [IO.File]::WriteAllBytes($backup, $cipher)
            $check = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($backup), $null, 'CurrentUser')
            if ((Get-HexDigest $check) -ne $file.BaseName) { throw 'Backup verification failed' }
            $saved++
            $total += $check.Length
        }
    }
    if ($saved -ne $keys.Count) { throw 'Incomplete backup' }
    Write-Host "Encrypted backup verified: $saved images, $total bytes."
} catch {
    throw "Private image maintenance failed during $stage. No database changes requested."
}
