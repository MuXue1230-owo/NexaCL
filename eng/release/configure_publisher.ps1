#Requires -Version 7.4
<#
Local publisher bootstrap. Default is a read-only inventory, -SelfTest is entirely
offline. Run the reviewed script from a trusted Windows checkout, never on pull
requests. New identities are independent of your personal key rings. Protect and
back up the per-user recovery file before migrating the publisher to another PC.
#>
[CmdletBinding(DefaultParameterSetName='Check')]
param(
    [Parameter(Mandatory,ParameterSetName='Apply')][switch]$Apply,
    [Parameter(ParameterSetName='Apply')][switch]$IncludeServiceInputs,
    [Parameter(Mandatory,ParameterSetName='SelfTest')][switch]$SelfTest
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$destination = 'MuXue1230-owo/NexaCL'
$market = 'MuXue1230-owo/NexaCL-Market-Sidecar'
$plugin = 'MuXue1230-owo/NexaCL-Plugin-Sidecar'
$pluginId = 1503969183
$destinationId = 1502946555
$marketId = 1503901259
$generated = @('GPG_PRIVATE_KEY','GPG_PASSPHRASE','NEXA_SHELL_SIGNING_PFX_BASE64','NEXA_SHELL_SIGNING_PFX_PASSWORD')
$external = @('MARKET_SIDECAR_READ_TOKEN','CLIENT_ID','LITTLESKIN_CLIENT_ID','PCLN_API_CLIENT_PFX_BASE64')
$oauthNames = @{
    CLIENT_ID = @('PCL_MS_CLIENT_ID','MS_CLIENT_ID','CLIENT_ID')
    LITTLESKIN_CLIENT_ID = @('PCL_LITTLESKIN_CLIENT_ID','LITTLESKIN_CLIENT_ID')
}
$utf8 = [Text.UTF8Encoding]::new($false)
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$vault = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) "NexaCL/Publisher/$destinationId"
$entropy = $utf8.GetBytes("NexaCL publisher $destination/$destinationId")
$recovery = Join-Path $vault 'publisher.dpapi'
$publicFile = Join-Path $vault 'GPG-PUBLIC-KEY.asc'

function Invoke-PublisherTool {
    param([string]$Tool, [string[]]$Arguments, [string]$StdinText = '')
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = (Get-Command -Name $Tool -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.RedirectStandardInput = $true
    $start.StandardInputEncoding = $utf8
    $start.StandardOutputEncoding = $utf8
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    foreach ($name in ($generated + $external + @('MS_CLIENT_ID','PCL_MS_CLIENT_ID','PCL_LITTLESKIN_CLIENT_ID','CURSEFORGE_API_KEY','NEXA_CURSEFORGE_API_KEY','NexaCurseForgeApiKey','GH_DEBUG','GH_HOST','GH_REPO','GIT_TRACE','GIT_TRACE_CURL','GIT_CURL_VERBOSE'))) {
        $null = $start.Environment.Remove($name)
    }
    $start.Environment['GH_HOST'] = 'github.com'
    $start.Environment['GH_PROMPT_DISABLED'] = '1'
    $proc = [Diagnostics.Process]::new()
    $proc.StartInfo = $start
    try {
        $null = $proc.Start()
        $stdout = $proc.StandardOutput.ReadToEndAsync()
        $stderr = $proc.StandardError.ReadToEndAsync()
        try { $proc.StandardInput.Write($StdinText) } finally { $proc.StandardInput.Close() }
        if (!$proc.WaitForExit(150000)) { $proc.Kill($true); throw "$Tool timed out" }
        if ($proc.ExitCode) {
            $kind = if ($Tool -ne 'gh') { 'local' }
                elseif ($Arguments[0] -eq 'secret') { 'secret provisioning' }

                else { 'inventory' }
            # Never include either diagnostic stream, even if the server echoes an input.
            $detail = $stderr.GetAwaiter().GetResult() + $stdout.GetAwaiter().GetResult()
            $code = [regex]::Match($detail,'HTTP [0-9]{3}').Value
            $cause = 'operation rejected'
            if ($detail -match 'timed out|timeout|connection reset|EOF|could not resolve|TLS handshake|error connecting') { $cause = 'network interrupted' }

            elseif ($detail -match 'organization policy|enterprise policy|not allowed') { $cause = 'repository policy' }
            throw "$Tool $kind failed (exit $($proc.ExitCode)) $code $cause."
        }
        return $stdout.GetAwaiter().GetResult()
    } finally { $proc.Dispose() }
}

function Get-PublisherJson([string]$ApiPath) {
    $raw = Invoke-PublisherTool gh @('api','--hostname','github.com',$ApiPath)
    return ConvertFrom-Json -InputObject $raw -Depth 20 -NoEnumerate
}

function Get-PublisherInputNames {
    $data = Get-PublisherJson "repos/$destination/actions/secrets?per_page=100"
    if ($data.total_count -ne $data.secrets.Count) { throw 'Unexpected secret list pagination.' }
    $names = @($data.secrets | ForEach-Object { $_.name })
    foreach ($name in $names) { $name }
    # Keep only names. Variables can satisfy the two public OAuth IDs and nothing else.
    $listed = Invoke-PublisherTool gh @('api','--hostname','github.com','--paginate',
        "repos/$destination/actions/variables?per_page=100",'--jq','.variables[] | select(.value != "") | .name')
    $variables = @($listed -split '\r?\n')
    foreach ($canonical in $oauthNames.Keys) {
        if ($names -notcontains $canonical -and @($oauthNames[$canonical] | Where-Object {
            $names -contains $_ -or $variables -contains $_
        }).Count) { $canonical }
    }
}

function Assert-PublisherRepository([string]$Slug,[long]$ExpectedId,[bool]$Private,[bool]$RequireAdmin=$true) {
    $repo = Get-PublisherJson "repos/$Slug"
    if ($repo.id -ne $ExpectedId -or $repo.full_name -cne $Slug -or ($RequireAdmin -and !$repo.permissions.admin) -or
        $repo.private -ne $Private -or $repo.archived -or $repo.disabled) { throw "Unexpected repository or permission for $Slug" }
}

function New-PublisherPassword {
    return [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))
}

function New-PublisherIdentity([string]$TempHome) {
    $baseArgs = @('--no-options','--homedir',$TempHome,'--batch','--no-tty')
    $loopback = $baseArgs + @('--pinentry-mode','loopback','--passphrase-fd','0')
    $password = New-PublisherPassword
    $identity = 'NexaCL Release Signing <releases@nexacl.invalid>'
    $null = Invoke-PublisherTool gpg ($loopback + @('--quick-generate-key',$identity,'ed25519','sign','0')) ($password + [char]10)
    $listing = Invoke-PublisherTool gpg ($baseArgs + @('--with-colons','--fingerprint','--list-keys'))
    $matchesFound = [regex]::Matches($listing,'(?m)^fpr:::::::::([A-F0-9]{40}):')
    if ($matchesFound.Count -ne 1) { throw 'Expected one dedicated publisher key.' }
    $fingerprint = $matchesFound[0].Groups[1].Value
    $publicKey = Invoke-PublisherTool gpg ($baseArgs + @('--armor','--export',$fingerprint))
    $privateKey = Invoke-PublisherTool gpg ($loopback + @('--armor','--export-secret-keys',$fingerprint)) ($password + [char]10)
    if (!$privateKey.StartsWith('-----BEGIN PGP PRIVATE KEY BLOCK-----') -or !$publicKey.StartsWith('-----BEGIN PGP PUBLIC KEY BLOCK-----')) {
        throw 'Incomplete signing identity.'
    }
    $pfxPassword = New-PublisherPassword
    $pfxPath = Join-Path $TempHome 'shell.pfx'
    $securePassword = ConvertTo-SecureString $pfxPassword -AsPlainText -Force
    try {
        & (Join-Path $PSScriptRoot 'prepare_windows_signing.ps1') -CreatePfxPath $pfxPath -ExportPassword $securePassword | Out-Null
    } finally { $securePassword.Dispose() }
    $pfx = [Convert]::ToBase64String([IO.File]::ReadAllBytes($pfxPath))
    return @{
        Fingerprint=$fingerprint; PublicKey=$publicKey
        Secrets=@{ GPG_PRIVATE_KEY=$privateKey; GPG_PASSPHRASE=$password
            NEXA_SHELL_SIGNING_PFX_BASE64=$pfx; NEXA_SHELL_SIGNING_PFX_PASSWORD=$pfxPassword }
    }
}

function Test-PublisherIdentity($Identity,[string]$VerifyHome) {
    if ($Identity.Fingerprint -cnotmatch '^[0-9A-F]{40}$' -or $Identity.Secrets.Count -lt $generated.Count) { throw 'Invalid recovery bundle.' }
    foreach ($keyName in $generated) {
        $bytes = $utf8.GetByteCount($Identity.Secrets[$keyName])
        if ($bytes -lt 32 -or $bytes -gt 49152) { throw "Unexpected size for $keyName" }
    }
    $baseArgs = @('--no-options','--homedir',$VerifyHome,'--batch','--no-tty')
    $null = Invoke-PublisherTool gpg ($baseArgs + @('--import')) $Identity.PublicKey
    $null = Invoke-PublisherTool gpg ($baseArgs + @('--import')) $Identity.Secrets.GPG_PRIVATE_KEY
    $sample = Join-Path $VerifyHome 'sample'
    [IO.File]::WriteAllText($sample,'NexaCL signing identity check',$utf8)
    $null = Invoke-PublisherTool gpg ($baseArgs + @('--pinentry-mode','loopback','--passphrase-fd','0','--local-user',
        ($Identity.Fingerprint + '!'),'--digest-algo','SHA256','--armor','--detach-sign',$sample)) ($Identity.Secrets.GPG_PASSPHRASE + [char]10)
    $verified = Invoke-PublisherTool gpg ($baseArgs + @('--status-fd','1','--verify',"$sample.asc",$sample))
    if (!$verified.Contains("[GNUPG:] VALIDSIG $($Identity.Fingerprint) ")) { throw 'GPG self-test failed.' }
    $cert = [Security.Cryptography.X509Certificates.X509Certificate2]::new(
        [Convert]::FromBase64String($Identity.Secrets.NEXA_SHELL_SIGNING_PFX_BASE64),
        $Identity.Secrets.NEXA_SHELL_SIGNING_PFX_PASSWORD,
        [Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet)
    try {
        if (!$cert.HasPrivateKey -or $cert.Subject -ne 'CN=NexaCL Explorer Integration' -or $cert.NotAfter -le (Get-Date)) { throw 'Invalid shell identity.' }
    } finally { $cert.Dispose() }
    Write-Host "Publisher $($Identity.Fingerprint) verified. Armored private key size $($utf8.GetByteCount($Identity.Secrets.GPG_PRIVATE_KEY)) bytes. Shell certificate verified."
}

function Protect-PublisherBundle($Identity) {
    $data = $utf8.GetBytes(($Identity | ConvertTo-Json -Depth 5 -Compress))
    try {
        return ,([Security.Cryptography.ProtectedData]::Protect($data,$entropy,[Security.Cryptography.DataProtectionScope]::CurrentUser))
    } finally { [Array]::Clear($data,0,$data.Length) }
}
function Read-PublisherBundle([byte[]]$Data) {
    $plain = [Security.Cryptography.ProtectedData]::Unprotect($Data,$entropy,[Security.Cryptography.DataProtectionScope]::CurrentUser)
    try { return ($utf8.GetString($plain) | ConvertFrom-Json -AsHashtable) }
    finally { [Array]::Clear($plain,0,$plain.Length) }
}

function Invoke-PublisherIsolation([scriptblock]$Body) {
    $parent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    $scratch = Join-Path $parent ('nexa-publisher-' + [Guid]::NewGuid().ToString('N'))
    $account = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetAccessRuleProtection($true,$false)
    $acl.SetOwner($account)
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($account,'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
    [IO.FileSystemAclExtensions]::Create([IO.DirectoryInfo]::new($scratch),$acl)
    $keyHome = Join-Path $scratch 'new'
    $verifyHome = Join-Path $scratch 'verify'
    try {
        $null = [IO.Directory]::CreateDirectory($keyHome)
        $null = [IO.Directory]::CreateDirectory($verifyHome)
        & $Body $keyHome $verifyHome
    } finally {
        foreach ($homePath in @($keyHome,$verifyHome)) {
            try { $null = Invoke-PublisherTool gpgconf @('--homedir',$homePath,'--kill','gpg-agent') }
            catch { Write-Warning 'Temporary agent shutdown needs inspection.' }
        }
        $absolute = (Resolve-Path -LiteralPath $scratch).Path
        if ($absolute -cne $scratch -or [IO.Path]::GetDirectoryName($absolute) -ne [IO.Path]::TrimEndingDirectorySeparator($parent) -or
            [IO.Path]::GetFileName($absolute) -notmatch '^nexa-publisher-[0-9a-f]{32}$' -or (Get-Item -LiteralPath $absolute).LinkType -or
            @(Get-ChildItem -LiteralPath $absolute -Recurse -Force -Attributes ReparsePoint).Count) { throw 'Unsafe temporary key directory.' }
        for ($attempt=0; $attempt -lt 10; $attempt++) {
            try { Remove-Item -LiteralPath $absolute -Recurse -Force -ErrorAction Stop; break }
            catch { if ($attempt -eq 9) { throw 'Temporary file cleanup failed.' }; Start-Sleep -Milliseconds 300 }
        }
    }
}

function Get-PublisherInputs {
    $values = @{}
    foreach ($name in $external) {
        $candidates = if ($oauthNames.ContainsKey($name)) { $oauthNames[$name] } else { @($name) }
        $value = $null
        foreach ($candidate in $candidates) {
            $value = [Environment]::GetEnvironmentVariable($candidate)
            if ($value) { break }
        }
        if (!$value) { continue }
        if ($value -match '[\r\n\x00]' -or $utf8.GetByteCount($value) -gt 49152 -or $value.Trim() -ne $value) { throw "Invalid input $name" }
        if ($name -eq 'PCLN_API_CLIENT_PFX_BASE64') {
            try {
                $certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new(
                    [Convert]::FromBase64String($value),[string]::Empty,
                    [Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet)
                try { if (!$certificate.HasPrivateKey -or $certificate.NotBefore -gt (Get-Date) -or $certificate.NotAfter -le (Get-Date)) { throw 'invalid' } }
                finally { $certificate.Dispose() }
            } catch { throw 'Invalid API client credential.' }
        }
        if ($name -eq 'MARKET_SIDECAR_READ_TOKEN' -and !$value.StartsWith('github_pat_')) {
            throw 'Provide a separate fine-grained, read-only Market credential.'
        }
        $values[$name] = $value
    }
    return $values
}

if ($SelfTest) {
    Invoke-PublisherIsolation {
        param($newHome,$verification)
        $sample = New-PublisherIdentity $newHome
        $roundtrip = Read-PublisherBundle (Protect-PublisherBundle $sample)
        Test-PublisherIdentity $roundtrip $verification
    }
    Write-Host 'Offline self-test passed. No repository changes.'
    exit 0
}

if ((Get-PublisherJson 'user').login -cne 'MuXue1230-owo') { throw 'Unexpected GitHub identity.' }
Assert-PublisherRepository $destination $destinationId $false
Assert-PublisherRepository $market $marketId $true
Assert-PublisherRepository $plugin $pluginId $false $false
$existing = @(Get-PublisherInputNames)
if ($Apply) {
    if (!$IsWindows -or $env:GITHUB_ACTIONS) { throw 'Provision only from a trusted local Windows desktop.' }
    $provided = if ($IncludeServiceInputs) { Get-PublisherInputs } else { @{} }
    if (!(Test-Path -LiteralPath $recovery) -and (@($generated | Where-Object { $existing -contains $_ }).Count)) {
        throw 'Existing identity found without matching local recovery. No changes made.'
    }
    $null = [IO.Directory]::CreateDirectory($vault)
    if ((Get-Item -LiteralPath $vault).LinkType -or (Get-ChildItem -LiteralPath $vault -Force -Attributes ReparsePoint)) { throw 'Unexpected link in publisher storage.' }
    $identity = Invoke-PublisherIsolation {
        param($newHome,$verification)
        if (!(Test-Path -LiteralPath $recovery)) {
            $fresh = New-PublisherIdentity $newHome
            $encrypted = Protect-PublisherBundle $fresh
            $bundle = Read-PublisherBundle $encrypted
            Test-PublisherIdentity $bundle $verification
            $stream = [IO.File]::Open($recovery,'CreateNew','Write','None')
            try { $stream.Write($encrypted,0,$encrypted.Length); $stream.Flush($true) } finally { $stream.Dispose() }
        } else {
            $bundle = Read-PublisherBundle ([IO.File]::ReadAllBytes($recovery))
            Test-PublisherIdentity $bundle $verification
        }
        return $bundle
    }
    if (Test-Path -LiteralPath $publicFile) {
        if ([IO.File]::ReadAllText($publicFile) -cne $identity.PublicKey) { throw 'Public identity changed.' }
    } else { [IO.File]::WriteAllText($publicFile,$identity.PublicKey,$utf8) }
    $pinned = (Get-Content -LiteralPath (Join-Path $root 'GPG-PUBLIC-KEY.asc') -Raw).Trim().Replace([string][char]13,'')
    if ($pinned -cne $identity.PublicKey.Trim().Replace([string][char]13,'')) {
        Write-Host "Review the public key at $publicFile."
        throw 'Update the reviewed public key and signing fingerprint before applying the new identity.'
    }
    $pinFile = Get-Content -LiteralPath (Join-Path $root 'eng/release/sign.py') -Raw
    if (!$pinFile.Contains('FINGERPRINT = "' + $identity.Fingerprint + '"')) { throw 'Release fingerprint mismatch.' }
    foreach ($name in ($generated + $external)) {
        if ($existing -contains $name) { continue }
        $value = if ($generated -contains $name) { $identity.Secrets[$name] } else { $provided[$name] }
        if ($value) {
            $null = Invoke-PublisherTool gh @('secret','set',$name,'--repo',"github.com/$destination") $value
            Write-Host "Configured $name."
        }
    }
    $existing = @(Get-PublisherInputNames)
    if (@($generated | Where-Object { $existing -notcontains $_ }).Count) { throw 'Missing signing inputs after provisioning.' }
    Write-Host "Public key: $publicFile"
}
$missing = @(($generated + $external) | Where-Object { $existing -notcontains $_ })
Write-Host "Required publisher inputs configured: $(($generated.Count + $external.Count) - $missing.Count) of $($generated.Count + $external.Count)."
if ($missing.Count) { Write-Host "Pending inputs: $($missing -join ', ')" }
