#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Instala ArgusMetadataCollector como Windows Service.

.DESCRIPTION
    Cria o serviço com start type "Automatic (Delayed Start)", configura
    recuperação automática em caso de falha (3 reinícios espaçados) e
    registra o EventLog source. Não inicia o serviço automaticamente —
    inicie manualmente após validar o appsettings.json.

.PARAMETER BinaryPath
    Caminho completo para o executável publicado do serviço.
    Default: pasta atual + 'ArgusMetadataCollector.exe'.

.PARAMETER ServiceAccount
    Conta sob a qual o serviço roda. Default: 'LocalSystem'.
    Para conta de domínio, use formato 'DOMAIN\user' e o script pedirá a senha.

.PARAMETER DisplayName
    Nome de exibição no Services.msc. Default: 'ArgusMetadataCollector - Coleta metadados de câmeras Axis em tempo real e armazena para consulta e exportação.'.

.EXAMPLE
    .\install-service.ps1
    .\install-service.ps1 -BinaryPath 'C:\Services\ArgusMetadataCollector\ArgusMetadataCollector.exe' -ServiceAccount 'MYDOMAIN\svc_account'
#>

param(
    [string]$BinaryPath = (Join-Path $PSScriptRoot '..\ArgusMetadataCollector.exe'),
    [string]$ServiceAccount = 'LocalSystem',
    [string]$DisplayName = 'ArgusMetadataCollector - Coleta metadados de câmeras Axis em tempo real e armazena para consulta e exportação.'
)

$ErrorActionPreference = 'Stop'
$ServiceName = 'ArgusMetadataCollector'

Write-Host "Instalando $ServiceName" -ForegroundColor Cyan

if (-not (Test-Path $BinaryPath)) {
    Write-Error "Executável não encontrado: $BinaryPath. Faça `dotnet publish -c Release -r win-x64` primeiro."
    exit 1
}
$BinaryPath = (Resolve-Path $BinaryPath).Path

if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
    Write-Warning "Serviço $ServiceName já existe. Desinstale primeiro com uninstall-service.ps1."
    exit 1
}

# Credencial para conta de domínio.
$credential = $null
if ($ServiceAccount -ne 'LocalSystem' -and $ServiceAccount -ne 'NT AUTHORITY\NetworkService' -and $ServiceAccount -ne 'NT AUTHORITY\LocalService') {
    $credential = Get-Credential -UserName $ServiceAccount -Message "Senha para $ServiceAccount"
}

# Cria o serviço.
$params = @{
    Name           = $ServiceName
    BinaryPathName = "`"$BinaryPath`""
    DisplayName    = $DisplayName
    Description    = 'Coleta metadados de câmeras Axis em tempo real e armazena para consulta e exportação.'
    StartupType    = 'AutomaticDelayedStart'
}
if ($credential) { $params['Credential'] = $credential }

New-Service @params | Out-Null
Write-Host "  Serviço criado." -ForegroundColor Green

# Configura recuperação automática: 3 reinícios espaçados (1min, 5min, 10min).
& sc.exe failure $ServiceName reset= 86400 actions= restart/60000/restart/300000/restart/600000 | Out-Null
Write-Host "  Recuperação configurada (3 reinícios escalonados)." -ForegroundColor Green

# Registra EventLog source.
if (-not [System.Diagnostics.EventLog]::SourceExists($ServiceName)) {
    [System.Diagnostics.EventLog]::CreateEventSource($ServiceName, 'Application')
    Write-Host "  EventLog source registrado." -ForegroundColor Green
}

Write-Host ""
Write-Host "Próximos passos:" -ForegroundColor Yellow
Write-Host "  1. Edite appsettings.json (e-mail, intervalo, watermark path)"
Write-Host "  2. Inicie o serviço:    Start-Service $ServiceName"
Write-Host "  3. Acompanhe os logs:   Get-Content logs\$ServiceName-Main-*.log -Wait -Tail 50"
Write-Host ""
