<#
.SYNOPSIS
    Instalador de MtaBridgeMcp: publica el servidor MCP y lo registra en los
    clientes de escritorio compatibles (MiniMax Code, OpenCode, Claude Code,
    Cursor, Windsurf, VS Code y Codex CLI).

.DESCRIPTION
    Publica el proyecto .NET 10 en una carpeta de instalacion, escribe el
    archivo de configuracion "mta-bridge.json" junto al ejecutable y anade (o
    actualiza) la entrada del servidor MCP en la configuracion de cada cliente.

    Es idempotente: ejecutarlo dos veces no duplica entradas ni destruye el
    resto del contenido de los archivos de configuracion.

.NOTES
    PowerShell 5.1. No se usan operadores de PowerShell 7 (&&, ||, ??).
#>

$ErrorActionPreference = 'Stop'

try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

# ===========================================================================
# Constantes
# ===========================================================================

$script:KnownClients = @('mcode', 'opencode', 'claude', 'cursor', 'windsurf', 'vscode', 'codex')
$script:DefaultServerUrl = 'http://127.0.0.1:22005'
$script:DefaultGameAddress = '127.0.0.1:22003'
$script:ExeName = 'MtaBridgeMcp.exe'
$script:ConfigName = 'mta-bridge.json'

# ===========================================================================
# Utilidades de salida
# ===========================================================================

function Write-Step { param([string]$Message) Write-Host "[*] $Message" -ForegroundColor Cyan }
function Write-Ok { param([string]$Message) Write-Host "[OK] $Message" -ForegroundColor Green }
function Write-Note { param([string]$Message) Write-Host "[i] $Message" -ForegroundColor Gray }
function Write-Warn { param([string]$Message) Write-Host "[!] $Message" -ForegroundColor Yellow }
function Write-Err { param([string]$Message) Write-Host "[X] $Message" -ForegroundColor Red }

# Enmascara un secreto para poder mostrarlo sin filtrarlo.
function ConvertTo-MaskedSecret {
    param([string]$Value)
    if ([string]::IsNullOrEmpty($Value)) { return '(vacia)' }
    if ($Value.Length -le 4) { return '***' }
    return $Value.Substring(0, 2) + '***' + $Value.Substring($Value.Length - 2)
}

# ===========================================================================
# JSON: lectura, escritura y conversion (sin herramientas de shell)
# ===========================================================================

function ConvertTo-JsonString {
    param([AllowEmptyString()][string]$Text)

    $builder = New-Object System.Text.StringBuilder
    [void]$builder.Append('"')
    foreach ($char in $Text.ToCharArray()) {
        $code = [int][char]$char
        if ($code -eq 34) { [void]$builder.Append('\"') }
        elseif ($code -eq 92) { [void]$builder.Append('\\') }
        elseif ($code -eq 8) { [void]$builder.Append('\b') }
        elseif ($code -eq 12) { [void]$builder.Append('\f') }
        elseif ($code -eq 10) { [void]$builder.Append('\n') }
        elseif ($code -eq 13) { [void]$builder.Append('\r') }
        elseif ($code -eq 9) { [void]$builder.Append('\t') }
        elseif ($code -lt 32 -or $code -gt 126) { [void]$builder.AppendFormat('\u{0:x4}', $code) }
        else { [void]$builder.Append($char) }
    }
    [void]$builder.Append('"')
    return $builder.ToString()
}

function ConvertTo-JsonText {
    param(
        [AllowNull()]$Value,
        [int]$Level = 0,
        [string]$Unit = '  '
    )

    if ($null -eq $Value) { return 'null' }
    if ($Value -is [bool]) { if ($Value) { return 'true' } else { return 'false' } }
    if ($Value -is [string]) { return (ConvertTo-JsonString -Text $Value) }
    if ($Value -is [int] -or $Value -is [long] -or $Value -is [double] -or $Value -is [decimal] -or $Value -is [single]) {
        return [string]::Format([System.Globalization.CultureInfo]::InvariantCulture, '{0}', $Value)
    }

    $pad = $Unit * $Level
    $padInner = $Unit * ($Level + 1)
    $parts = New-Object System.Collections.Generic.List[string]

    if ($Value -is [System.Collections.IDictionary]) {
        foreach ($key in $Value.Keys) {
            $parts.Add($padInner + (ConvertTo-JsonString -Text ([string]$key)) + ': ' + (ConvertTo-JsonText -Value $Value[$key] -Level ($Level + 1) -Unit $Unit))
        }
        if ($parts.Count -eq 0) { return '{}' }
        return "{`n" + ($parts -join ",`n") + "`n" + $pad + '}'
    }

    if ($Value -is [System.Collections.IEnumerable]) {
        foreach ($item in $Value) {
            $parts.Add($padInner + (ConvertTo-JsonText -Value $item -Level ($Level + 1) -Unit $Unit))
        }
        if ($parts.Count -eq 0) { return '[]' }
        return "[`n" + ($parts -join ",`n") + "`n" + $pad + ']'
    }

    foreach ($prop in $Value.PSObject.Properties) {
        $parts.Add($padInner + (ConvertTo-JsonString -Text $prop.Name) + ': ' + (ConvertTo-JsonText -Value $prop.Value -Level ($Level + 1) -Unit $Unit))
    }
    if ($parts.Count -eq 0) { return '{}' }
    return "{`n" + ($parts -join ",`n") + "`n" + $pad + '}'
}

# Devuelve la unidad de sangria usada en el archivo (para no reformatearlo).
function Get-JsonIndentUnit {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) { return '  ' }
    try {
        $lines = [System.IO.File]::ReadAllLines($Path)
    } catch {
        return '  '
    }

    foreach ($line in $lines) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $trimmed = $line.TrimStart()
        if ($trimmed.StartsWith('}')) { continue }
        $indent = $line.Substring(0, $line.Length - $trimmed.Length)
        if ($indent.Length -gt 0) { return $indent }
    }
    return '  '
}

function Read-JsonFile {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return [pscustomobject]@{ Ok = $true; Data = (New-Object psobject); Exists = $false; Error = '' }
    }

    try {
        $text = [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8)
    } catch {
        return [pscustomobject]@{ Ok = $false; Data = $null; Exists = $true; Error = $_.Exception.Message }
    }

    if ([string]::IsNullOrWhiteSpace($text)) {
        return [pscustomobject]@{ Ok = $true; Data = (New-Object psobject); Exists = $true; Error = '' }
    }

    try {
        $data = $text | ConvertFrom-Json
    } catch {
        return [pscustomobject]@{ Ok = $false; Data = $null; Exists = $true; Error = $_.Exception.Message }
    }

    if ($data -isnot [System.Management.Automation.PSCustomObject]) {
        return [pscustomobject]@{ Ok = $false; Data = $null; Exists = $true; Error = 'La raiz del JSON no es un objeto.' }
    }

    return [pscustomobject]@{ Ok = $true; Data = $data; Exists = $true; Error = '' }
}

function Write-JsonFile {
    param(
        [string]$Path,
        [object]$Object,
        [string]$Unit = '  '
    )

    $json = ConvertTo-JsonText -Value $Object -Level 0 -Unit $Unit
    $dir = Split-Path -Parent $Path
    if ($dir -and -not (Test-Path -LiteralPath $dir)) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
    [System.IO.File]::WriteAllText($Path, $json + "`n", (New-Object System.Text.UTF8Encoding($false)))
}

# Anade o actualiza un miembro dentro de la clave raiz indicada.
function Set-JsonMember {
    param(
        [object]$Root,
        [string]$RootKey,
        [string]$MemberName,
        [object]$Value
    )

    $container = $null
    if ($Root.PSObject.Properties.Name -contains $RootKey) { $container = $Root.$RootKey }
    if ($null -eq $container -or $container -isnot [System.Management.Automation.PSCustomObject]) {
        $container = New-Object psobject
        $Root | Add-Member -NotePropertyName $RootKey -NotePropertyValue $container -Force
    }

    $container | Add-Member -NotePropertyName $MemberName -NotePropertyValue $Value -Force
    return $container
}

function Remove-JsonMember {
    param(
        [object]$Root,
        [string]$RootKey,
        [string]$MemberName
    )

    if (-not ($Root.PSObject.Properties.Name -contains $RootKey)) { return $false }
    $container = $Root.$RootKey
    if ($null -eq $container -or $container -isnot [System.Management.Automation.PSCustomObject]) { return $false }
    if (-not ($container.PSObject.Properties.Name -contains $MemberName)) { return $false }
    $container.PSObject.Properties.Remove($MemberName)
    return $true
}

# ===========================================================================
# TOML (Codex CLI)
# ===========================================================================

function ConvertTo-TomlString {
    param([string]$Text)
    $escaped = $Text.Replace('\', '\\').Replace('"', '\"')
    return '"' + $escaped + '"'
}

# Inserta o replaces la seccion [mcp_servers.mtasa] sin tocar el resto del TOML.
function Set-TomlMcpSection {
    param(
        [string]$Path,
        [string]$Section,
        [string]$Command,
        [string[]]$CommandArgs
    )

    $lines = @()
    if (Test-Path -LiteralPath $Path) {
        $lines = [System.IO.File]::ReadAllLines($Path)
    }

    $argText = ($CommandArgs | ForEach-Object { '"' + $_.Replace('\', '\\').Replace('"', '\"') + '"' }) -join ', '
    $block = @(
        "[$Section]"
        ('command = ' + (ConvertTo-TomlString -Text $Command))
        ("args = [$argText]")
    )

    $out = New-Object System.Collections.Generic.List[string]
    $inSection = $false
    $inserted = $false

    foreach ($line in $lines) {
        $trimmed = $line.Trim()
        if ($trimmed -eq "[$Section]" -or $trimmed -eq "[mcp_servers.`"$Section.Split('.')[-1]`"]") {
            $inSection = $true
            continue
        }
        if ($inSection) {
            if ($trimmed.StartsWith('[')) {
                $inSection = $false
                foreach ($item in $block) { $out.Add($item) }
                $out.Add('')
                $inserted = $true
            } else {
                continue
            }
        }
        $out.Add($line)
    }

    if (-not $inserted) {
        if ($out.Count -gt 0 -and -not [string]::IsNullOrWhiteSpace($out[$out.Count - 1])) { $out.Add('') }
        foreach ($item in $block) { $out.Add($item) }
    }

    $dir = Split-Path -Parent $Path
    if ($dir -and -not (Test-Path -LiteralPath $dir)) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
    [System.IO.File]::WriteAllText($Path, (($out -join "`r`n") + "`r`n"), (New-Object System.Text.UTF8Encoding($false)))
}

function Remove-TomlMcpSection {
    param(
        [string]$Path,
        [string]$Section
    )

    if (-not (Test-Path -LiteralPath $Path)) { return $false }
    $lines = [System.IO.File]::ReadAllLines($Path)
    $out = New-Object System.Collections.Generic.List[string]
    $inSection = $false
    $removed = $false

    foreach ($line in $lines) {
        $trimmed = $line.Trim()
        if ($trimmed -eq "[$Section]" -or $trimmed -eq "[mcp_servers.`"$Section.Split('.')[-1]`"]") {
            $inSection = $true
            $removed = $true
            continue
        }
        if ($inSection) {
            if ($trimmed.StartsWith('[')) { $inSection = $false } else { continue }
        }
        $out.Add($line)
    }

    if ($removed) {
        [System.IO.File]::WriteAllText($Path, (($out -join "`r`n") + "`r`n"), (New-Object System.Text.UTF8Encoding($false)))
    }
    return $removed
}

# ===========================================================================
# Deteccion de entorno
# ===========================================================================

function Get-UserProfilePath {
    if ($env:USERPROFILE) { return $env:USERPROFILE }
    if ($env:HOME) { return $env:HOME }
    return $env:USERPROFILE
}

function Find-MtaClientInstall {
    $roots = @()
    foreach ($base in @(${env:ProgramFiles(x86)}, $env:ProgramFiles, $env:LOCALAPPDATA)) {
        if (-not $base) { continue }
        $roots += $base
    }

    $candidates = New-Object System.Collections.Generic.List[string]
    foreach ($base in $roots) {
        foreach ($name in @('MTA San Andreas 1.6', 'MTA: San Andreas 1.6')) {
            $candidates.Add((Join-Path $base $name))
        }
    }

    foreach ($base in $roots) {
        if (-not (Test-Path -LiteralPath $base)) { continue }
        $found = Get-ChildItem -Path $base -Directory -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -like 'MTA*San Andreas*' }
        foreach ($item in $found) { $candidates.Add($item.FullName) }
    }

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
    return ''
}

# Normaliza una ruta de servidor: devuelve la raiz y la carpeta de resources.
# Acepta la raiz del servidor o la ruta directa a mods/deathmatch/resources.
function Get-ServerPaths {
    param([string]$Path)

    $p = [string]$Path
    while ($p.Length -gt 3 -and ($p.EndsWith('\') -or $p.EndsWith('/'))) { $p = $p.Substring(0, $p.Length - 1) }

    $parts = @($p -split '[\\/]')
    $n = $parts.Count
    if ($n -ge 3) {
        if (($parts[$n - 1] -ieq 'resources') -and ($parts[$n - 2] -ieq 'deathmatch') -and ($parts[$n - 3] -ieq 'mods')) {
            $root = if ($n -eq 3) { $parts[0] } else { ($parts[0..($n - 4)] -join '\') }
            return [pscustomobject]@{ Root = $root; Resources = $p }
        }
    }

    $resources = Join-Path (Join-Path (Join-Path $p 'mods') 'deathmatch') 'resources'
    return [pscustomobject]@{ Root = $p; Resources = $resources }
}

function Test-ServerDirectory {
    param([string]$Path)

    if (-not $Path) { return $false }
    if (-not (Test-Path -LiteralPath $Path)) { return $false }

    foreach ($exe in @('MTA Server.exe', 'MTAServer.exe', 'mta-server', 'MTAServer')) {
        if (Test-Path -LiteralPath (Join-Path $Path $exe)) { return $true }
    }

    $resources = Join-Path (Join-Path (Join-Path $Path 'mods') 'deathmatch') 'resources'
    return (Test-Path -LiteralPath $resources)
}

function Find-ServerExecutable {
    param([string]$Root)

    if (-not $Root) { return '' }
    foreach ($exe in @('MTA Server.exe', 'MTAServer.exe')) {
        $candidate = Join-Path $Root $exe
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
    $nested = Join-Path $Root 'server'
    foreach ($exe in @('MTA Server.exe', 'MTAServer.exe')) {
        $candidate = Join-Path $nested $exe
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
    return ''
}

# Busca servidores MTA en las carpetas habituales y devuelve los candidatos.
function Find-ServerCandidates {
    $candidates = New-Object System.Collections.Generic.List[string]

    $mta = Find-MtaClientInstall
    if ($mta) {
        foreach ($sub in @('server', '')) {
            $candidate = if ($sub) { Join-Path $mta $sub } else { $mta }
            if (-not $candidates.Contains($candidate)) { $candidates.Add($candidate) }
        }
    }

    $patterns = @(
        (Join-Path $env:SystemDrive 'Users\*\Desktop\Development\*'),
        (Join-Path $env:SystemDrive 'Users\*\Desktop\*'),
        (Join-Path $env:SystemDrive 'MTA*'),
        (Join-Path $env:SystemDrive 'Program Files*\MTA*'),
        (Join-Path $env:SystemDrive 'Program Files (x86)\MTA*')
    )
    foreach ($pattern in $patterns) {
        $items = Get-ChildItem -Path $pattern -Directory -ErrorAction SilentlyContinue
        foreach ($item in $items) {
            if (-not $candidates.Contains($item.FullName)) { $candidates.Add($item.FullName) }
        }
    }

    $result = New-Object System.Collections.Generic.List[string]
    foreach ($candidate in $candidates) {
        if (Test-ServerDirectory -Path $candidate) { $result.Add($candidate) }
    }
    return $result
}

function Find-MtaServerDirectory {
    param([string]$Requested)

    if ($Requested) {
        if (-not (Test-Path -LiteralPath $Requested)) { return '' }
        $paths = Get-ServerPaths -Path $Requested
        return $paths.Root
    }

    $candidates = Find-ServerCandidates
    if ($candidates.Count -eq 1) { return $candidates[0] }
    return ''
}

function Get-GameAddressFromUrl {
    param([string]$Url, [string]$Fallback = '127.0.0.1:22003')

    try {
        $uri = New-Object System.Uri($Url)
        $host = $uri.Host
        if (-not $host) { return $Fallback }
        if ($host -eq '127.0.0.1' -or $host -eq 'localhost' -or $host -eq '0.0.0.0' -or $host -eq '::1') {
            return $Fallback
        }
        return $host + ':22003'
    } catch {
        return $Fallback
    }
}

function Test-CommandExists {
    param([string]$Name)
    return [bool](Get-Command $Name -ErrorAction SilentlyContinue)
}

function Test-ClientInstalled {
    param([string]$Client)

    switch ($Client) {
        'mcode' {
            return (Test-Path -LiteralPath (Join-Path (Get-UserProfilePath) '.minimax'))
        }
        'opencode' {
            if (Test-CommandExists 'opencode') { return $true }
            if (Test-Path -LiteralPath (Join-Path (Get-UserProfilePath) '.config\opencode')) { return $true }
            return (Test-Path -LiteralPath (Join-Path (Get-Location).Path 'opencode.json'))
        }
        'claude' {
            return (Test-CommandExists 'claude')
        }
        'cursor' {
            if (Test-CommandExists 'cursor') { return $true }
            return (Test-Path -LiteralPath (Join-Path (Get-UserProfilePath) '.cursor'))
        }
        'windsurf' {
            if (Test-CommandExists 'windsurf') { return $true }
            return (Test-Path -LiteralPath (Join-Path (Get-UserProfilePath) '.codeium\windsurf'))
        }
        'vscode' {
            if (Test-CommandExists 'code') { return $true }
            return (Test-Path -LiteralPath (Join-Path (Get-Location).Path '.vscode'))
        }
        'codex' {
            if (Test-CommandExists 'codex') { return $true }
            return (Test-Path -LiteralPath (Join-Path (Get-UserProfilePath) '.codex'))
        }
    }
    return $false
}

function Get-ClientConfigPath {
    param([string]$Client)

    switch ($Client) {
        'mcode' { return (Join-Path (Get-UserProfilePath) '.minimax\mcp.json') }
        'opencode' {
            $local = Join-Path (Get-Location).Path 'opencode.json'
            if (Test-Path -LiteralPath $local) { return $local }
            return (Join-Path (Get-UserProfilePath) '.config\opencode\opencode.json')
        }
        'cursor' {
            $globalDir = Join-Path (Get-UserProfilePath) '.cursor'
            if (Test-Path -LiteralPath $globalDir) { return (Join-Path $globalDir 'mcp.json') }
            return (Join-Path (Get-Location).Path '.cursor\mcp.json')
        }
        'windsurf' { return (Join-Path (Get-UserProfilePath) '.codeium\windsurf\mcp_config.json') }
        'vscode' { return (Join-Path (Get-Location).Path '.vscode\mcp.json') }
        'codex' { return (Join-Path (Get-UserProfilePath) '.codex\config.toml') }
    }
    return ''
}

function Get-ClientLabel {
    param([string]$Client)
    switch ($Client) {
        'mcode' { return 'MiniMax Code (MCode)' }
        'opencode' { return 'OpenCode' }
        'claude' { return 'Claude Code' }
        'cursor' { return 'Cursor' }
        'windsurf' { return 'Windsurf' }
        'vscode' { return 'VS Code' }
        'codex' { return 'Codex CLI' }
    }
    return $Client
}

# ===========================================================================
# Registro en clientes
# ===========================================================================

function Register-JsonClient {
    param(
        [string]$Client,
        [string]$ConfigPath,
        [string]$RootKey,
        [string]$EntryName,
        [object]$Entry
    )

    $read = Read-JsonFile -Path $ConfigPath
    if (-not $read.Ok) {
        Write-Err ("No se puede leer {0}: {1}. El archivo no se ha modificado." -f $ConfigPath, $read.Error)
        return 'fallo'
    }

    Set-JsonMember -Root $read.Data -RootKey $RootKey -MemberName $EntryName -Value $Entry | Out-Null
    $unit = Get-JsonIndentUnit -Path $ConfigPath
    Write-JsonFile -Path $ConfigPath -Object $read.Data -Unit $unit
    return 'ok'
}

function Unregister-JsonClient {
    param(
        [string]$ConfigPath,
        [string]$RootKey,
        [string]$EntryName
    )

    if (-not (Test-Path -LiteralPath $ConfigPath)) { return 'ausente' }
    $read = Read-JsonFile -Path $ConfigPath
    if (-not $read.Ok) {
        Write-Warn ("No se puede leer {0}: {1}. El archivo no se ha modificado." -f $ConfigPath, $read.Error)
        return 'fallo'
    }

    $removed = Remove-JsonMember -Root $read.Data -RootKey $RootKey -MemberName $EntryName
    if (-not $removed) { return 'ausente' }

    $unit = Get-JsonIndentUnit -Path $ConfigPath
    Write-JsonFile -Path $ConfigPath -Object $read.Data -Unit $unit
    return 'ok'
}

function Register-ClaudeClient {
    param([string]$ExePath)

    if (-not (Test-CommandExists 'claude')) { return 'sin-cli' }

    try {
        & claude mcp add --scope user mtasa -- $ExePath --mcp 2>&1 | Out-Null
        $code = $LASTEXITCODE
        if ($code -ne 0) {
            & claude mcp add mtasa -- $ExePath --mcp 2>&1 | Out-Null
            $code = $LASTEXITCODE
        }
    } catch {
        return 'fallo'
    }

    if ($code -eq 0) { return 'ok' }

    try {
        $list = & claude mcp list 2>&1 | Out-String
        if ($list -match 'mtasa') { return 'ok' }
    } catch { }

    return 'fallo'
}

function Unregister-ClaudeClient {
    if (-not (Test-CommandExists 'claude')) { return 'sin-cli' }
    try {
        & claude mcp remove --scope user mtasa 2>&1 | Out-Null
        $code = $LASTEXITCODE
        if ($code -ne 0) {
            & claude mcp remove mtasa 2>&1 | Out-Null
            $code = $LASTEXITCODE
        }
    } catch {
        return 'fallo'
    }
    if ($code -eq 0) { return 'ok' }
    try {
        $list = & claude mcp list 2>&1 | Out-String
        if ($list -notmatch 'mtasa') { return 'ok' }
    } catch { }
    return 'fallo'
}

# ===========================================================================
# Resources del servidor y ACL
# ===========================================================================

# Copia los resources del repositorio a la carpeta de resources del servidor.
function Install-BridgeResources {
    param(
        [string]$RepoResources,
        [string]$TargetResources,
        [bool]$Force
    )

    $result = [pscustomobject]@{ Installed = @(); Skipped = @(); Error = '' }

    if (-not $RepoResources -or -not (Test-Path -LiteralPath $RepoResources)) {
        $result.Error = "No se encontro la carpeta de resources del repositorio: $RepoResources"
        return $result
    }

    $dirs = Get-ChildItem -Path $RepoResources -Directory -ErrorAction SilentlyContinue
    if (-not $dirs -or $dirs.Count -eq 0) {
        $result.Error = "No hay resources que instalar en $RepoResources"
        return $result
    }

    foreach ($dir in $dirs) {
        $target = Join-Path $TargetResources $dir.Name
        if ((Test-Path -LiteralPath $target) -and -not $Force) {
            $result.Skipped += $dir.Name
            continue
        }
        try {
            New-Item -ItemType Directory -Path $target -Force | Out-Null
            Copy-Item -Path (Join-Path $dir.FullName '*') -Destination $target -Recurse -Force -ErrorAction Stop
            $result.Installed += $dir.Name
        } catch {
            $result.Error = "No se pudo copiar $($dir.Name): $($_.Exception.Message)"
            return $result
        }
    }
    return $result
}

# Devuelve el cuerpo del fragmento ACL sin la declaracion XML ni los comentarios.
function Get-AclFragmentBlocks {
    param([string]$FragmentPath)

    $blocks = New-Object System.Collections.Generic.List[string]
    $inComment = $false

    foreach ($line in [System.IO.File]::ReadAllLines($FragmentPath)) {
        $trimmed = $line.Trim()
        if ($trimmed.StartsWith('<?xml')) { continue }
        if ($inComment) {
            if ($trimmed.Contains('-->')) { $inComment = $false }
            continue
        }
        if ($trimmed.StartsWith('<!--')) {
            if (-not $trimmed.Contains('-->')) { $inComment = $true }
            continue
        }
        if ($trimmed -eq '') { continue }
        $blocks.Add($line)
    }
    return $blocks
}

# Aplica el fragmento ACL al acl.xml del servidor (con copia de seguridad).
function Apply-BridgeAcl {
    param(
        [string]$AclPath,
        [string]$FragmentPath
    )

    $result = [pscustomobject]@{ Status = 'ok'; Message = ''; Backup = '' }

    if (-not $FragmentPath -or -not (Test-Path -LiteralPath $FragmentPath)) {
        $result.Status = 'error'
        $result.Message = "No se encontro el fragmento ACL: $FragmentPath"
        return $result
    }

    if (-not (Test-Path -LiteralPath $AclPath)) {
        $result.Status = 'sin-archivo'
        $result.Message = "No existe $AclPath. Aplica a mano el fragmento $FragmentPath dentro del <acl> raiz."
        return $result
    }

    $original = [System.IO.File]::ReadAllText($AclPath)
    $lines = [System.IO.File]::ReadAllLines($AclPath)
    $newLine = if ($original.Contains("`r`n")) { "`r`n" } else { "`n" }

    $work = New-Object System.Collections.Generic.List[string]
    foreach ($line in $lines) { $work.Add($line) }

    $hasHttpAcl = $false
    $hasEveryone = $false
    foreach ($line in $work) {
        if ($line -match '<acl\s+name\s*=\s*"HttpAccessACL"') { $hasHttpAcl = $true }
        if ($line -match '<group\s+name\s*=\s*"Everyone"') { $hasEveryone = $true }
    }

    $changed = $false

    # 1) El grupo Everyone debe referenciar el ACL de acceso HTTP.
    if ($hasEveryone) {
        $groupStart = -1
        for ($i = 0; $i -lt $work.Count; $i++) {
            if ($work[$i] -match '<group\s+name\s*=\s*"Everyone"') { $groupStart = $i; break }
        }
        if ($groupStart -ge 0) {
            $groupEnd = -1
            for ($i = $groupStart; $i -lt $work.Count; $i++) {
                if ($work[$i].Trim() -eq '</group>') { $groupEnd = $i; break }
            }
            $alreadyThere = $false
            if ($groupEnd -gt $groupStart) {
                for ($i = $groupStart; $i -le $groupEnd; $i++) {
                    if ($work[$i] -match '<acl\s+name\s*=\s*"HttpAccessACL"') { $alreadyThere = $true; break }
                }
            }
            if (-not $alreadyThere) {
                $indent = '    '
                for ($i = $groupStart + 1; $i -le $groupEnd; $i++) {
                    $text = $work[$i]
                    if ($text.Trim() -eq '') { continue }
                    $indent = $text.Substring(0, $text.Length - $text.TrimStart().Length)
                    break
                }
                $work.Insert($groupStart + 1, ($indent + '<acl name="HttpAccessACL"></acl>'))
                $changed = $true
                $result.Message = 'Se ha anadido <acl name="HttpAccessACL"></acl> al grupo Everyone.'
            }
        }
    }

    # 2) Los bloques del fragmento van dentro del <acl> raiz.
    if (-not $hasHttpAcl) {
        $blocks = Get-AclFragmentBlocks -FragmentPath $FragmentPath
        $rootClose = -1
        for ($i = $work.Count - 1; $i -ge 0; $i--) {
            if ($work[$i].Trim() -eq '</acl>') { $rootClose = $i; break }
        }
        if ($rootClose -ge 0 -and $blocks.Count -gt 0) {
            for ($i = $blocks.Count - 1; $i -ge 0; $i--) { $work.Insert($rootClose, $blocks[$i]) }
            $changed = $true
            if ($result.Message) { $result.Message = $result.Message + ' ' }
            $result.Message = $result.Message + 'Se han insertado los bloques del fragmento ACL.'
        }
    } elseif (-not $changed) {
        $result.Message = 'El ACL de acceso HTTP ya estaba aplicado.'
    }

    if (-not $changed) {
        $result.Status = 'sin-cambios'
        return $result
    }

    $backup = $AclPath + '.bak-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
    try {
        Copy-Item -LiteralPath $AclPath -Destination $backup -Force -ErrorAction Stop
        [System.IO.File]::WriteAllText($AclPath, (($work -join $newLine) + $newLine), (New-Object System.Text.UTF8Encoding($false)))
    } catch {
        $result.Status = 'error'
        $result.Message = "No se pudo escribir $AclPath : $($_.Exception.Message)"
        return $result
    }

    $result.Backup = $backup
    return $result
}

# ===========================================================================
# Ayuda
# ===========================================================================

function Show-Help {
    Write-Host @'
MtaBridgeMcp - instalador del servidor MCP para MTA:SA

USO
  install.ps1 [opciones]

OPCIONES
  --dest <ruta>           Carpeta de instalacion. Por defecto %LOCALAPPDATA%\mta-bridge-mcp.
  --clients <lista>       Clientes a registrar, separados por comas. Valores validos:
                          mcode, opencode, claude, cursor, windsurf, vscode, codex.
                          Por defecto se registran solo los clientes detectados.
  --all                   Registra en todos los clientes conocidos, esten o no instalados.
  --skip-build            No compila: usa el ejecutable que ya esta en --dest o en dist/.
  --exe <ruta>            Usa un ejecutable ya compilado en lugar de compilar.
                          La configuracion se escribe junto a ese ejecutable.
  --server-url <url>      URL del puente aiBridge. Por defecto http://127.0.0.1:22005.
  --server-dir <ruta>     Carpeta del servidor MTA (para detectar "MTA Server.exe" y resources).
                          Acepta la raiz del servidor o la ruta directa a mods/deathmatch/resources.
  --install-resources     Copia los resources del repositorio (resources/) al servidor:
                          <serverDir>/mods/deathmatch/resources/<nombre>.
  --force-resources       Sobrescribe los resources ya instalados.
  --apply-acl             Aplica el fragmento ACL del repositorio (server-files/acl-fragment.xml)
                          al acl.xml del servidor. Guarda una copia de seguridad antes de tocarlo.
  --active-server <n>     Perfil activo que se escribe en mta-bridge.json.
  --force-config          Regenera mta-bridge.json aunque ya exista.
  --uninstall             Quita el MCP de los clientes.
  --purge-config          Con --uninstall, borra tambien mta-bridge.json de la carpeta destino.
  --help, -h              Muestra esta ayuda.

EJEMPLOS
  install.ps1
  install.ps1 --clients mcode,opencode
  install.ps1 --dest "C:\herramientas\mta-bridge-mcp" --server-dir "D:\MTA\server"
  install.ps1 --server-dir "D:\MTA\server" --install-resources --apply-acl
  install.ps1 --skip-build --exe "C:\herramientas\mta-bridge-mcp\MtaBridgeMcp.exe"
  install.ps1 --uninstall
'@
}

# ===========================================================================
# Parseo de argumentos (acepta --opcion valor y --opcion=valor)
# ===========================================================================

$Options = @{
    Dest             = ''
    Clients          = ''
    All              = $false
    SkipBuild        = $false
    Exe              = ''
    ServerUrl        = $script:DefaultServerUrl
    ServerDir        = ''
    InstallResources = $false
    ForceResources   = $false
    ApplyAcl         = $false
    ActiveServer     = ''
    ForceConfig      = $false
    Uninstall        = $false
    PurgeConfig      = $false
    Help             = $false
}

$valueOptions = @('dest', 'clients', 'exe', 'server-url', 'server-dir', 'active-server')
$index = 0
$parseError = ''

while ($index -lt $args.Count) {
    $raw = [string]$args[$index]
    $index++

    if ($raw.StartsWith('-')) {
        $body = $raw.TrimStart('-')
        $name = $body
        $value = $null

        if ($body.Contains('=')) {
            $parts = $body.Split('=', 2)
            $name = $parts[0]
            $value = $parts[1]
        } elseif ($valueOptions -contains $name.ToLowerInvariant()) {
            if ($index -lt $args.Count) {
                $value = [string]$args[$index]
                $index++
            } else {
                $parseError = "Falta el valor de la opcion --$name."
            }
        }

        switch ($name.ToLowerInvariant()) {
            'dest' { $Options.Dest = [string]$value }
            'clients' { $Options.Clients = [string]$value }
            'all' { $Options.All = $true }
            'skip-build' { $Options.SkipBuild = $true }
            'exe' { $Options.Exe = [string]$value }
            'server-url' { $Options.ServerUrl = [string]$value }
            'server-dir' { $Options.ServerDir = [string]$value }
            'install-resources' { $Options.InstallResources = $true }
            'force-resources' { $Options.ForceResources = $true }
            'apply-acl' { $Options.ApplyAcl = $true }
            'active-server' { $Options.ActiveServer = [string]$value }
            'force-config' { $Options.ForceConfig = $true }
            'uninstall' { $Options.Uninstall = $true }
            'purge-config' { $Options.PurgeConfig = $true }
            'help' { $Options.Help = $true }
            'h' { $Options.Help = $true }
            default { $parseError = "Opcion desconocida: $raw" }
        }
    } else {
        $parseError = "Argumento inesperado: $raw"
    }

    if ($parseError) { break }
}

if ($parseError) {
    Write-Err $parseError
    Write-Host ''
    Show-Help
    exit 1
}

if ($Options.Help) {
    Show-Help
    exit 0
}

# ===========================================================================
# Seleccion de clientes
# ===========================================================================

$selectedClients = @()

if ($Options.Clients) {
    foreach ($item in ($Options.Clients -split ',')) {
        $name = $item.Trim().ToLowerInvariant()
        if (-not $name) { continue }
        if ($script:KnownClients -notcontains $name) {
            Write-Err ("Cliente desconocido: '{0}'. Validos: {1}." -f $name, ($script:KnownClients -join ', '))
            exit 1
        }
        if ($selectedClients -notcontains $name) { $selectedClients += $name }
    }
    if ($selectedClients.Count -eq 0) {
        Write-Err 'La lista de clientes esta vacia.'
        exit 1
    }
} elseif ($Options.All) {
    $selectedClients = $script:KnownClients
} else {
    foreach ($client in $script:KnownClients) {
        if (Test-ClientInstalled -Client $client) { $selectedClients += $client }
    }
}

# ===========================================================================
# Rutas de destino y del ejecutable
# ===========================================================================

if (-not $Options.Dest) {
    $localAppData = [Environment]::GetFolderPath('LocalApplicationData')
    if (-not $localAppData) { $localAppData = Join-Path (Get-UserProfilePath) 'AppData\Local' }
    $Options.Dest = Join-Path $localAppData 'mta-bridge-mcp'
}

try { $destPath = [System.IO.Path]::GetFullPath($Options.Dest) } catch { $destPath = $Options.Dest }

$repoRoot = $PSScriptRoot
if (-not $repoRoot) { $repoRoot = (Get-Location).Path }
$projectPath = Join-Path $repoRoot 'MtaBridgeMcp.csproj'
$distPath = Join-Path $repoRoot 'dist'

$exePath = ''
$configFolder = $destPath

if ($Options.Uninstall) {
    Write-Note 'Modo desinstalacion: no se compila ni se publica nada.'
} elseif ($Options.Exe) {
    if (-not (Test-Path -LiteralPath $Options.Exe)) {
        Write-Err ("El ejecutable indicado no existe: {0}" -f $Options.Exe)
        exit 1
    }
    $exePath = [System.IO.Path]::GetFullPath($Options.Exe)
    $configFolder = Split-Path -Parent $exePath
    Write-Note ("Se usa el ejecutable indicado: {0}" -f $exePath)
    Write-Note ("La configuracion se escribe en su misma carpeta: {0}" -f $configFolder)
} elseif ($Options.SkipBuild) {
    $candidate = Join-Path $destPath $script:ExeName
    if (Test-Path -LiteralPath $candidate) {
        $exePath = $candidate
    } else {
        $distExe = Join-Path $distPath $script:ExeName
        if (Test-Path -LiteralPath $distExe) {
            if (-not (Test-Path -LiteralPath $destPath)) {
                New-Item -ItemType Directory -Path $destPath -Force | Out-Null
            }
            Copy-Item -Path (Join-Path $distPath 'MtaBridgeMcp*') -Destination $destPath -Force -ErrorAction SilentlyContinue
            # La configuracion del usuario no se copia: se genera en el paso siguiente si no existe.
            if (Test-Path -LiteralPath (Join-Path $distPath 'Data')) {
                Copy-Item -Path (Join-Path $distPath 'Data') -Destination $destPath -Recurse -Force -ErrorAction SilentlyContinue
            }
            $exePath = $candidate
            Write-Note ("Ejecutable copiado desde dist/ a {0}" -f $destPath)
        } else {
            Write-Err ("No se encontro {0} en --dest ni en dist/. Usa --exe <ruta> o quita --skip-build." -f $script:ExeName)
            exit 1
        }
    }
} else {
    if (-not (Test-Path -LiteralPath $projectPath)) {
        Write-Err ("No se encontro el proyecto {0}. Ejecuta el instalador desde la carpeta del repositorio." -f $projectPath)
        exit 1
    }

    Write-Step 'Comprobando .NET SDK...'
    if (-not (Test-CommandExists 'dotnet')) {
        Write-Err 'No se encontro dotnet en el PATH. Instala el SDK de .NET 10 y vuelve a intentarlo.'
        exit 1
    }

    $sdkList = @()
    try {
        $sdkList = & dotnet --list-sdks 2>&1 | Out-String
        if ($LASTEXITCODE -ne 0) { $sdkList = '' }
    } catch {
        $sdkList = ''
    }

    $hasNet10 = ($sdkList -split "`r?`n" | Where-Object { $_ -match '^\s*10\.' }).Count -gt 0
    if (-not $hasNet10) {
        Write-Warn 'No se detecta el SDK 10 de .NET. Se continua con el SDK disponible; puede que la publicacion falle.'
    }

    if (-not (Test-Path -LiteralPath $destPath)) {
        New-Item -ItemType Directory -Path $destPath -Force | Out-Null
    }

    Write-Step ("Publicando en {0}..." -f $destPath)
    & dotnet publish $projectPath -c Release -o $destPath
    if ($LASTEXITCODE -ne 0) {
        Write-Err 'La publicacion fallo. Revisa el mensaje anterior.'
        exit 1
    }

    $exePath = Join-Path $destPath $script:ExeName
    if (-not (Test-Path -LiteralPath $exePath)) {
        Write-Err ("La publicacion termino pero no se encontro {0} en {1}." -f $script:ExeName, $destPath)
        exit 1
    }
}

# ===========================================================================
# Deteccion de MTA (cliente y servidor)
# ===========================================================================

Write-Step 'Buscando la instalacion de MTA:SA...'

$mtaInstall = Find-MtaClientInstall
$coreConfigPath = ''
$screenshotsPath = ''

if ($mtaInstall) {
    Write-Ok ("Cliente de juego: {0}" -f $mtaInstall)
    $coreCandidate = Join-Path (Join-Path (Join-Path $mtaInstall 'MTA') 'config') 'coreconfig.xml'
    if (Test-Path -LiteralPath $coreCandidate) {
        $coreConfigPath = $coreCandidate
        Write-Ok ("coreconfig.xml: {0}" -f $coreConfigPath)
    }
    $shotCandidate = Join-Path (Join-Path $mtaInstall 'MTA') 'screenshots'
    if (Test-Path -LiteralPath $shotCandidate) { $screenshotsPath = $shotCandidate }
} else {
    Write-Warn 'No se encontro una instalacion de MTA:SA en las rutas habituales.'
}

$serverDirectory = Find-MtaServerDirectory -Requested $Options.ServerDir
$serverExecutable = ''
$resourcesRoot = ''
$manageProcess = $false
$serverResourcesPath = ''

if ($serverDirectory) {
    $serverPaths = Get-ServerPaths -Path $serverDirectory
    $serverResourcesPath = $serverPaths.Resources
    Write-Ok ("Servidor MTA: {0}" -f $serverDirectory)
    $serverExecutable = Find-ServerExecutable -Root $serverDirectory
    if ($serverExecutable) { $manageProcess = $true }
    if (Test-Path -LiteralPath $serverResourcesPath) { $resourcesRoot = $serverResourcesPath }
} elseif ($Options.ServerDir) {
    Write-Warn ("No se encontro un servidor MTA valido en {0}." -f $Options.ServerDir)
} else {
    $candidates = Find-ServerCandidates
    if ($candidates.Count -gt 1) {
        Write-Warn 'Hay varios servidores MTA candidatos. Elige uno con --server-dir <ruta>:'
        foreach ($candidate in $candidates) { Write-Host ("    - {0}" -f $candidate) }
    } else {
        Write-Note 'No se encontro ningun servidor MTA. Indica la ruta con --server-dir <ruta>.'
    }
}

$gameAddress = Get-GameAddressFromUrl -Url $Options.ServerUrl -Fallback $script:DefaultGameAddress
$activeServer = if ($Options.ActiveServer) { $Options.ActiveServer } else { 'local-test' }

# ===========================================================================
# Escritura de mta-bridge.json
# ===========================================================================

$configPath = Join-Path $configFolder $script:ConfigName
$configWritten = $false
$configSkipped = $false

$template = @'
{
  "activeServer": "__ACTIVE_SERVER__",
  "servers": {
    "local-test": {
      "baseAddress": "__BASE_ADDRESS__",
      "apiKey": "__API_KEY__",
      "gameAddress": "__GAME_ADDRESS__",
      "resourcesRoot": "__RESOURCES_ROOT__",
      "manageProcess": __MANAGE_PROCESS__,
      "serverExecutable": "__SERVER_EXECUTABLE__",
      "serverWorkingDirectory": "__SERVER_WORKING_DIR__",
      "serverArguments": [],
      "startupTimeoutSeconds": 60,
      "shutdownTimeoutSeconds": 15,
      "useProxy": false
    }
  },
  "game": {
    "resolution": "1366x768x32",
    "windowed": true,
    "disableDeviceSelection": true,
    "coreConfigPath": "__CORE_CONFIG_PATH__",
    "screenshotsPath": "__SCREENSHOTS_PATH__"
  },
  "wiki": {
    "enabled": true,
    "baseUrl": "https://wiki.multitheftauto.com/wiki/",
    "maxConcurrentRequests": 3
  }
}
'@

if ($Options.Uninstall) {
    # En modo desinstalacion no se escribe la configuracion.
    $configSkipped = $true
} elseif (Test-Path -LiteralPath $configPath) {
    if ($Options.ForceConfig) {
        Write-Warn ("Se regenera {0} (--force-config)." -f $configPath)
    } else {
        Write-Warn ("{0} ya existe: se respeta tal cual (usa --force-config para regenerarlo)." -f $configPath)
        $configSkipped = $true
    }
}

if (-not $configSkipped) {
    $content = $template.
    Replace('__ACTIVE_SERVER__', (ConvertTo-JsonString -Text $activeServer)).
    Replace('__BASE_ADDRESS__', (ConvertTo-JsonString -Text $Options.ServerUrl)).
    Replace('__API_KEY__', (ConvertTo-JsonString -Text 'default')).
    Replace('__GAME_ADDRESS__', (ConvertTo-JsonString -Text $gameAddress)).
    Replace('__RESOURCES_ROOT__', (ConvertTo-JsonString -Text $resourcesRoot)).
    Replace('__MANAGE_PROCESS__', $(if ($manageProcess) { 'true' } else { 'false' })).
    Replace('__SERVER_EXECUTABLE__', (ConvertTo-JsonString -Text $serverExecutable)).
    Replace('__SERVER_WORKING_DIR__', (ConvertTo-JsonString -Text $serverDirectory)).
    Replace('__CORE_CONFIG_PATH__', (ConvertTo-JsonString -Text $coreConfigPath)).
    Replace('__SCREENSHOTS_PATH__', (ConvertTo-JsonString -Text $screenshotsPath))

    $dir = Split-Path -Parent $configPath
    if ($dir -and -not (Test-Path -LiteralPath $dir)) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
    [System.IO.File]::WriteAllText($configPath, ($content -replace "`r`n", "`n"), (New-Object System.Text.UTF8Encoding($false)))
    $configWritten = $true
    Write-Ok ("Configuracion escrita: {0}" -f $configPath)
}

# ===========================================================================
# Registro / desregistro en clientes
# ===========================================================================

$registered = New-Object System.Collections.Generic.List[string]
$registeredClientIds = New-Object System.Collections.Generic.List[string]
$skipped = New-Object System.Collections.Generic.List[string]
$pending = New-Object System.Collections.Generic.List[string]

function Get-ClientEntry {
    param([string]$Client, [string]$Exe)

    switch ($Client) {
        'mcode' {
            return [pscustomobject]@{
                RootKey = 'mcpServers'
                EntryName = 'MtaBridge'
                Entry = [pscustomobject]@{
                    type        = 'stdio'
                    enabled     = $true
                    configured  = $true
                    builtin     = $false
                    description = 'Puente MCP para MTA:SA: control del servidor, tests, cliente de juego, capturas y wiki.'
                    command     = $Exe
                    args        = @('--mcp')
                }
            }
        }
        'opencode' {
            return [pscustomobject]@{
                RootKey = 'mcp'
                EntryName = 'mtasa'
                Entry = [pscustomobject]@{
                    type    = 'local'
                    command = @($Exe, '--mcp')
                    enabled = $true
                }
            }
        }
        'cursor' {
            return [pscustomobject]@{
                RootKey = 'mcpServers'
                EntryName = 'mtasa'
                Entry = [pscustomobject]@{
                    command = $Exe
                    args    = @('--mcp')
                }
            }
        }
        'windsurf' {
            return [pscustomobject]@{
                RootKey = 'mcpServers'
                EntryName = 'mtasa'
                Entry = [pscustomobject]@{
                    command = $Exe
                    args    = @('--mcp')
                }
            }
        }
        'vscode' {
            return [pscustomobject]@{
                RootKey = 'servers'
                EntryName = 'mtasa'
                Entry = [pscustomobject]@{
                    type    = 'stdio'
                    command = $Exe
                    args    = @('--mcp')
                }
            }
        }
    }
    return $null
}

if ($Options.Uninstall) {
    Write-Step 'Quitando el MCP de los clientes...'
    foreach ($client in $selectedClients) {
        $label = Get-ClientLabel -Client $client
        switch ($client) {
            'claude' {
                $state = Unregister-ClaudeClient
                if ($state -eq 'ok') { $registered.Add("$label (claude mcp remove)") }
                elseif ($state -eq 'sin-cli') { $skipped.Add("$label (CLI no disponible)") }
                else { $skipped.Add("$label (no se pudo quitar)") }
            }
            'codex' {
                $path = Get-ClientConfigPath -Client $client
                $removed = Remove-TomlMcpSection -Path $path -Section 'mcp_servers.mtasa'
                if ($removed) { $registered.Add("$label ($path)") }
                else { $skipped.Add("$label (sin entrada)") }
            }
            default {
                $info = Get-ClientEntry -Client $client -Exe $exePath
                if (-not $info) { continue }
                $path = Get-ClientConfigPath -Client $client
                $state = Unregister-JsonClient -ConfigPath $path -RootKey $info.RootKey -EntryName $info.EntryName
                if ($state -eq 'ok') { $registered.Add("$label ($path)") }
                elseif ($state -eq 'ausente') { $skipped.Add("$label (sin entrada)") }
                else { $skipped.Add("$label (no se pudo quitar)") }
            }
        }
    }

    if ($Options.PurgeConfig -and (Test-Path -LiteralPath $configPath)) {
        Remove-Item -LiteralPath $configPath -Force
        Write-Ok ("Eliminado {0}" -f $configPath)
    } elseif ($Options.PurgeConfig) {
        Write-Note ("No habia {0} que borrar." -f $configPath)
    }
} else {
    Write-Step 'Registrando el MCP en los clientes...'
    foreach ($client in $selectedClients) {
        $label = Get-ClientLabel -Client $client

        if ($client -eq 'claude') {
            $state = Register-ClaudeClient -ExePath $exePath
            if ($state -eq 'ok') {
                $registered.Add("$label (claude mcp add)")
                $registeredClientIds.Add('claude')
            } elseif ($state -eq 'sin-cli') {
                $skipped.Add("$label (CLI no disponible)")
                $pending.Add(('claude mcp add --scope user mtasa -- "{0}" --mcp' -f $exePath))
            } else {
                $skipped.Add("$label (no se pudo registrar)")
                $pending.Add(('claude mcp add --scope user mtasa -- "{0}" --mcp' -f $exePath))
            }
            continue
        }

        if ($client -eq 'codex') {
            $path = Get-ClientConfigPath -Client $client
            try {
                Set-TomlMcpSection -Path $path -Section 'mcp_servers.mtasa' -Command $exePath -CommandArgs @('--mcp')
                $registered.Add("$label ($path)")
                $registeredClientIds.Add('codex')
            } catch {
                $skipped.Add("$label ($($_.Exception.Message))")
            }
            continue
        }

        $info = Get-ClientEntry -Client $client -Exe $exePath
        if (-not $info) { continue }
        $path = Get-ClientConfigPath -Client $client
        $state = Register-JsonClient -Client $client -ConfigPath $path -RootKey $info.RootKey -EntryName $info.EntryName -Entry $info.Entry
        if ($state -eq 'ok') {
            $registered.Add("$label ($path)")
            $registeredClientIds.Add($client)
        } else {
            $skipped.Add("$label (no se pudo registrar)")
        }
    }
}

# ===========================================================================
# Resources del servidor y ACL
# ===========================================================================

$resourcesMessage = ''
$aclMessage = ''

if ($Options.Uninstall) {
    $resourcesMessage = 'no aplica en modo desinstalacion'
    $aclMessage = 'no aplica en modo desinstalacion'
} else {
    if ($Options.InstallResources) {
        if (-not $serverDirectory) {
            $resourcesMessage = 'no instalados: falta --server-dir <ruta>'
            Write-Warn $resourcesMessage
        } else {
            Write-Step 'Instalando los resources en el servidor...'
            $repoResources = Join-Path $repoRoot 'resources'
            $resourceResult = Install-BridgeResources -RepoResources $repoResources -TargetResources $serverResourcesPath -Force $Options.ForceResources
            if ($resourceResult.Error) {
                $resourcesMessage = $resourceResult.Error
                Write-Warn $resourceResult.Error
            } else {
                foreach ($name in $resourceResult.Installed) { Write-Ok ("Resource instalado: {0}" -f $name) }
                foreach ($name in $resourceResult.Skipped) { Write-Note ("Resource ya instalado (no se toca): {0}" -f $name) }
                if ($resourceResult.Installed.Count -gt 0) {
                    $resourcesMessage = ($resourceResult.Installed -join ', ')
                } else {
                    $resourcesMessage = 'todos ya estaban instalados'
                }
            }
        }
    } else {
        $resourcesMessage = 'no instalados: usa --install-resources'
    }

    if ($Options.ApplyAcl) {
        if (-not $serverDirectory) {
            $aclMessage = 'no aplicado: falta --server-dir <ruta>'
            Write-Warn $aclMessage
        } else {
            Write-Step 'Aplicando el fragmento ACL al servidor...'
            $aclPath = Join-Path (Join-Path (Join-Path $serverDirectory 'mods') 'deathmatch') 'acl.xml'
            $fragmentPath = Join-Path (Join-Path $repoRoot 'server-files') 'acl-fragment.xml'
            $aclResult = Apply-BridgeAcl -AclPath $aclPath -FragmentPath $fragmentPath
            switch ($aclResult.Status) {
                'ok' {
                    Write-Ok ("ACL aplicado: {0}" -f $aclPath)
                    if ($aclResult.Backup) { Write-Note ("Copia de seguridad: {0}" -f $aclResult.Backup) }
                    if ($aclResult.Message) { Write-Note $aclResult.Message }
                    $aclMessage = 'aplicado'
                }
                'sin-archivo' {
                    Write-Warn $aclResult.Message
                    $aclMessage = 'no aplicado: falta el acl.xml del servidor'
                }
                'sin-cambios' {
                    Write-Note $aclResult.Message
                    $aclMessage = 'sin cambios: ya estaba aplicado'
                }
                default {
                    Write-Warn $aclResult.Message
                    $aclMessage = 'no aplicado'
                }
            }
        }
    } else {
        $aclMessage = 'no aplicado: usa --apply-acl'
    }
}

# ===========================================================================
# Resumen
# ===========================================================================

Write-Host ''
Write-Step 'Resumen'
Write-Host ("  Instalacion:  {0}" -f $configFolder)
if ($configWritten) {
    Write-Host ("  Configuracion: {0}" -f $configPath)
    Write-Host ("  Servidor MCP: {0} --mcp" -f $exePath)
    Write-Host ("  Servidor MTA: {0}" -f (ConvertTo-MaskedSecret -Text $Options.ServerUrl))
    Write-Host ("  Perfil activo: {0}" -f $activeServer)
} elseif ($Options.Uninstall) {
    Write-Host ("  Configuracion: {0} ({1})" -f $configPath, $(if (Test-Path -LiteralPath $configPath) { 'se conserva' } else { 'no existe' }))
} else {
    Write-Host ("  Configuracion: {0} (sin cambios)" -f $configPath)
}

Write-Host ''
Write-Host '  Clientes registrados:'
if ($registered.Count -eq 0) { Write-Host '    (ninguno)' }
foreach ($item in $registered) { Write-Host ("    - {0}" -f $item) }

Write-Host ''
Write-Host '  Clientes omitidos:'
if ($skipped.Count -eq 0) { Write-Host '    (ninguno)' }
foreach ($item in $skipped) { Write-Host ("    - {0}" -f $item) }

if ($pending.Count -gt 0) {
    Write-Host ''
    Write-Host '  Comandos pendientes de ejecucion manual:'
    foreach ($item in $pending) { Write-Host ("    {0}" -f $item) }
}

Write-Host ''
Write-Host '  Snippet JSON para cualquier otro cliente:'
Write-Host '  {'
Write-Host '    "mcpServers": {'
Write-Host '      "mtasa": {'
Write-Host ("        `"command`": `"{0}`"," -f $exePath)
Write-Host '        "args": ["--mcp"]'
Write-Host '      }'
Write-Host '    }'
Write-Host '  }'

Write-Host ''
Write-Host ("  Resources: {0}" -f $resourcesMessage)
Write-Host ("  ACL: {0}" -f $aclMessage)
Write-Host '  Recordatorio: anade "start aiBridge" y "start aiBridgeDemo" al server.cfg del servidor.'

Write-Host ''
Write-Host '  Estado (util para continuar automaticamente):'
Write-Host ("  CONFIG={0}" -f $configPath)
Write-Host ("  EXE={0}" -f $exePath)
Write-Host ("  CLIENTS={0}" -f ($registeredClientIds -join ','))

Write-Host ''
Write-Ok 'Instalacion completada.'
exit 0
