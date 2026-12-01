param(
    [Parameter(Mandatory = $true)]
    [string]$ArtifactPath,

    [Parameter(Mandatory = $true)]
    [string]$DeployPath,

    [Parameter(Mandatory = $true)]
    [string]$HealthCheckUrl,

    [switch]$EnableNotifications
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Test-PreservedItem {
    param([System.IO.FileSystemInfo]$Item)

    if ($Item.Name -ilike 'appsettings*.json') {
        return $true
    }

    return $Item.Name -iin @(
        'web.config',
        'app_offline.htm',
        'media',
        'Logs',
        'registerKey.txt',
        'registerKey.txt.lock',
        'oneTimeToken.txt',
        'oneTimeToken.txt.lock'
    )
}

function Test-ArtifactExcludedItem {
    param([System.IO.FileSystemInfo]$Item)

    return $Item.Name -ieq 'web.config' -or $Item.Name -ilike 'appsettings*.json'
}

function Get-OrAddXmlChild {
    param([System.Xml.XmlElement]$Parent, [string]$Name)

    $children = $Parent.SelectNodes($Name)
    if ($children.Count -gt 1) {
        throw "Duplicate IIS configuration element: $Name"
    }
    if ($children.Count -eq 1) {
        return $children[0]
    }
    return $Parent.AppendChild($Parent.OwnerDocument.CreateElement($Name))
}

function Set-BgmUploadLimit {
    param([System.Xml.XmlDocument]$Config, [string]$Limit)

    $changed = $false
    $legacyLocations = @($Config.DocumentElement.SelectNodes('location') |
        Where-Object { $_.GetAttribute('path').TrimEnd('/') -ieq 'api/admin/bgm/tracks' })
    foreach ($location in $legacyLocations) {
        $node = $location.SelectSingleNode('system.webServer/security/requestFiltering/requestLimits')
        if ($null -eq $node -or $node.GetAttribute('maxAllowedContentLength') -ne '4294967295') {
            continue
        }
        $node.RemoveAttribute('maxAllowedContentLength')
        $changed = $true
        while ($node -ne $location -and $node.Attributes.Count -eq 0 -and !$node.SelectSingleNode('*')) {
            $parent = $node.ParentNode
            [void]$parent.RemoveChild($node)
            $node = $parent
        }
        if ($node -eq $location -and $location.Attributes.Count -eq 1 -and !$location.SelectSingleNode('*')) {
            [void]$location.ParentNode.RemoveChild($location)
        }
    }

    # The in-process ASP.NET Core handler requires application-level IIS settings.
    # Only the BGM upload action opts out of ASP.NET Core's regular request limit.
    $node = $Config.SelectSingleNode('/configuration/location[@path="."]/system.webServer')
    if ($null -eq $node) {
        $node = Get-OrAddXmlChild -Parent $Config.DocumentElement -Name 'system.webServer'
    }
    foreach ($name in @('security', 'requestFiltering', 'requestLimits')) {
        $node = Get-OrAddXmlChild -Parent $node -Name $name
    }
    if ($node.GetAttribute('maxAllowedContentLength') -eq $Limit) {
        return $changed
    }
    $node.SetAttribute('maxAllowedContentLength', $Limit)
    return $true
}

function Remove-ItemWithRetry {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path,

        # SSE connections and hosted workers can outlive the initial offline delay.
        # Allow IIS its shutdown window before treating a loaded assembly as stuck.
        [int]$MaxAttempts = 75,

        [int]$DelaySeconds = 2
    )

    for ($attempt = 1; $attempt -le $MaxAttempts; $attempt++) {
        try {
            if (Test-Path -LiteralPath $Path) {
                Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop
            }

            return
        }
        catch {
            if ($attempt -eq $MaxAttempts) {
                throw
            }

            Write-Host "Waiting for IIS to release $Path (attempt $attempt/$MaxAttempts)."
            Start-Sleep -Seconds $DelaySeconds
        }
    }
}

$artifactRoot = (Resolve-Path -LiteralPath $ArtifactPath).Path
$deployRoot = (Resolve-Path -LiteralPath $DeployPath).Path
$deployRoot = $deployRoot.TrimEnd(
    [System.IO.Path]::DirectorySeparatorChar,
    [System.IO.Path]::AltDirectorySeparatorChar)

if ((Split-Path -Leaf $deployRoot) -ine 'ToBeClarify_API') {
    throw "Refusing to deploy to unexpected directory: $deployRoot"
}

if (-not (Test-Path -LiteralPath (Join-Path $artifactRoot 'ToBeClarify.Api.dll') -PathType Leaf)) {
    throw "The API artifact does not contain ToBeClarify.Api.dll: $artifactRoot"
}

$webConfigPath = Join-Path $deployRoot 'web.config'
if (-not (Test-Path -LiteralPath $webConfigPath -PathType Leaf)) {
    throw "The IIS web.config file was not found: $webConfigPath"
}

$bgmLimit = $null
$artifactWebConfig = Join-Path $artifactRoot 'web.config'
if (Test-Path -LiteralPath $artifactWebConfig -PathType Leaf) {
    $artifactConfig = New-Object System.Xml.XmlDocument
    $artifactConfig.Load($artifactWebConfig)
    $bgmLimitNode = $artifactConfig.SelectSingleNode(
        '/configuration/location[@path="."]/system.webServer/security/requestFiltering/requestLimits/@maxAllowedContentLength')
    if ($null -ne $bgmLimitNode) {
        $parsedLimit = [uint32]0
        if (-not [uint32]::TryParse($bgmLimitNode.Value, [ref]$parsedLimit) -or $parsedLimit -eq 0) {
            throw 'Invalid BGM upload request limit in the publish artifact.'
        }
        $bgmLimit = $parsedLimit.ToString([Globalization.CultureInfo]::InvariantCulture)
    }
}

$originalWebConfig = $null
$serverConfig = $null
$bgmConfigChanged = $false
if ($EnableNotifications -or $null -ne $bgmLimit) {
    $originalWebConfig = [System.IO.File]::ReadAllBytes($webConfigPath)
    $serverConfig = New-Object System.Xml.XmlDocument
    $serverConfig.PreserveWhitespace = $true
    $serverConfig.Load($webConfigPath)
}
if ($null -ne $bgmLimit) {
    $bgmConfigChanged = Set-BgmUploadLimit -Config $serverConfig -Limit $bgmLimit
}
if ($EnableNotifications) {
    $aspNetCoreNodes = $serverConfig.SelectNodes('//system.webServer/aspNetCore')
    if ($aspNetCoreNodes.Count -ne 1) {
        throw 'Expected exactly one IIS aspNetCore configuration before enabling notifications.'
    }
    $aspNetCore = $aspNetCoreNodes[0]
    $variables = $aspNetCore.SelectSingleNode('environmentVariables')
    if ($null -eq $variables) {
        $variables = $serverConfig.CreateElement('environmentVariables')
        [void]$aspNetCore.AppendChild($variables)
    }
    $notificationVariables = @($variables.SelectNodes('environmentVariable') |
        Where-Object { $_.GetAttribute('name') -ieq 'Notifications__Enabled' })
    if ($notificationVariables.Count -gt 1) {
        throw 'Duplicate Notifications__Enabled IIS settings; resolve before deployment.'
    }
    if ($notificationVariables.Count -eq 0) {
        $notificationVariable = $serverConfig.CreateElement('environmentVariable')
        [void]$variables.AppendChild($notificationVariable)
    }
    else {
        $notificationVariable = $notificationVariables[0]
    }
    $notificationVariable.SetAttribute('name', 'Notifications__Enabled')
    $notificationVariable.SetAttribute('value', 'true')
}

if (-not (Get-ChildItem -LiteralPath $deployRoot -Filter 'appsettings*.json' -File)) {
    throw "No server appsettings file was found in: $deployRoot"
}

if ([string]::IsNullOrWhiteSpace($HealthCheckUrl)) {
    throw 'API_HEALTHCHECK_URL is not configured.'
}

$offlinePath = Join-Path $deployRoot 'app_offline.htm'
if (Test-Path -LiteralPath $offlinePath) {
    throw "An app_offline.htm file already exists. Remove it manually before deploying: $offlinePath"
}

$backupRoot = Join-Path $env:RUNNER_TEMP 'tobeclarify-api-rollback'
if (Test-Path -LiteralPath $backupRoot) {
    Remove-Item -LiteralPath $backupRoot -Recurse -Force
}
New-Item -Path $backupRoot -ItemType Directory | Out-Null

$existingApplicationItems = Get-ChildItem -LiteralPath $deployRoot -Force |
    Where-Object { -not (Test-PreservedItem $_) }

foreach ($item in $existingApplicationItems) {
    Copy-Item -LiteralPath $item.FullName -Destination $backupRoot -Recurse -Force
}

$offlineCreated = $false
$serverConfigWritten = $false

try {
    Set-Content -LiteralPath $offlinePath -Value 'API deployment in progress.' -Encoding UTF8
    $offlineCreated = $true
    Start-Sleep -Seconds 5

    foreach ($item in $existingApplicationItems) {
        Remove-ItemWithRetry -Path $item.FullName
    }

    foreach ($item in (Get-ChildItem -LiteralPath $artifactRoot -Force)) {
        if (-not (Test-ArtifactExcludedItem $item)) {
            Copy-Item -LiteralPath $item.FullName -Destination $deployRoot -Recurse -Force
        }
    }

    if (-not (Test-Path -LiteralPath (Join-Path $deployRoot 'ToBeClarify.Api.dll') -PathType Leaf)) {
        throw 'Deployment verification failed because ToBeClarify.Api.dll is missing.'
    }

    if ($EnableNotifications -or $bgmConfigChanged) {
        $serverConfigWritten = $true
        $serverConfig.Save($webConfigPath)
        $verifiedConfig = New-Object System.Xml.XmlDocument
        $verifiedConfig.Load($webConfigPath)
    }
    if ($bgmConfigChanged) {
        if (Set-BgmUploadLimit -Config $verifiedConfig -Limit $bgmLimit) {
            throw 'The BGM upload request limit was not persisted in IIS configuration.'
        }
        Write-Host 'Configured the API application-level IIS request limit for BGM uploads.'
    }
    if ($EnableNotifications) {
        $verifiedFlag = $verifiedConfig.SelectSingleNode('//system.webServer/aspNetCore/environmentVariables/environmentVariable[@name="Notifications__Enabled"]')
        if ($null -eq $verifiedFlag -or $verifiedFlag.GetAttribute('value') -ne 'true') {
            throw 'Notification enablement was not persisted in IIS configuration.'
        }
        Write-Host 'Configured Notifications__Enabled=true for the API process.'
    }

    Remove-Item -LiteralPath $offlinePath -Force
    $offlineCreated = $false

    $healthCheckSucceeded = $false
    for ($attempt = 1; $attempt -le 10; $attempt++) {
        try {
            $separator = if ($HealthCheckUrl.Contains('?')) { '&' } else { '?' }
            $cacheBuster = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
            $checkUrl = "$HealthCheckUrl${separator}deploymentCheck=$cacheBuster-$attempt"
            $response = Invoke-WebRequest -Uri $checkUrl -UseBasicParsing -TimeoutSec 15

            if ($response.StatusCode -ge 200 -and $response.StatusCode -lt 400) {
                $healthCheckSucceeded = $true
                break
            }
        }
        catch {
            if ($attempt -eq 10) {
                throw
            }
        }

        Start-Sleep -Seconds 3
    }

    if (-not $healthCheckSucceeded) {
        throw "API health check failed: $HealthCheckUrl"
    }

    if ($null -ne $bgmLimit) {
        $probeUrl = [Uri]::new([Uri]$HealthCheckUrl, "/api/admin/bgm/tracks?deploymentCheck=$cacheBuster")
        try {
            $probe = Invoke-WebRequest -Uri $probeUrl.AbsoluteUri -UseBasicParsing -TimeoutSec 15
            $probeStatus = [int]$probe.StatusCode
        }
        catch {
            if ($null -eq $_.Exception.Response) { throw }
            $probeStatus = [int]$_.Exception.Response.StatusCode
        }
        if ($probeStatus -ne 401) {
            throw "BGM tracks health check expected HTTP 401, received HTTP $probeStatus."
        }
        Write-Host 'Verified anonymous BGM tracks request returned HTTP 401.'
    }

    Write-Host "API deployment and health check completed: $deployRoot"
}
catch {
    Write-Warning 'API deployment failed. Restoring the previous files.'

    if (-not (Test-Path -LiteralPath $offlinePath)) {
        Set-Content -LiteralPath $offlinePath -Value 'API rollback in progress.' -Encoding UTF8
        $offlineCreated = $true
        Start-Sleep -Seconds 5
    }

    if ($serverConfigWritten) {
        [System.IO.File]::WriteAllBytes($webConfigPath, $originalWebConfig)
        Write-Host 'Restored the previous IIS web.config.'
    }

    Get-ChildItem -LiteralPath $deployRoot -Force |
        Where-Object { -not (Test-PreservedItem $_) } |
        ForEach-Object { Remove-ItemWithRetry -Path $_.FullName }

    foreach ($item in (Get-ChildItem -LiteralPath $backupRoot -Force)) {
        Copy-Item -LiteralPath $item.FullName -Destination $deployRoot -Recurse -Force
    }

    throw
}
finally {
    if ($offlineCreated -and (Test-Path -LiteralPath $offlinePath)) {
        Remove-Item -LiteralPath $offlinePath -Force
    }
}
