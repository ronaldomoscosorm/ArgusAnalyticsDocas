#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Desinstala ArgusMetadataCollector do Windows.

.DESCRIPTION
    Para o serviço (se rodando), remove o registro do Service Control Manager
    e opcionalmente remove o EventLog source.

.PARAMETER KeepEventLogSource
    Mantém o EventLog source registrado. Use quando for reinstalar em seguida.
#>

param(
    [switch]$KeepEventLogSource
)

$ErrorActionPreference = 'Stop'
$ServiceName = 'ArgusMetadataCollector'

Write-Host "Desinstalando $ServiceName" -ForegroundColor Cyan

$svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if (-not $svc) {
    Write-Warning "Serviço $ServiceName não está instalado."
    exit 0
}

if ($svc.Status -ne 'Stopped') {
    Write-Host "  Parando serviço..." -ForegroundColor Yellow
    Stop-Service -Name $ServiceName -Force
    # Aguarda até 30s o processo encerrar limpo.
    $svc.WaitForStatus('Stopped', (New-TimeSpan -Seconds 30))
}

Remove-Service -Name $ServiceName
Write-Host "  Serviço removido." -ForegroundColor Green

if (-not $KeepEventLogSource) {
    if ([System.Diagnostics.EventLog]::SourceExists($ServiceName)) {
        [System.Diagnostics.EventLog]::DeleteEventSource($ServiceName)
        Write-Host "  EventLog source removido." -ForegroundColor Green
    }
}

Write-Host ""
Write-Host "$ServiceName desinstalado." -ForegroundColor Green
