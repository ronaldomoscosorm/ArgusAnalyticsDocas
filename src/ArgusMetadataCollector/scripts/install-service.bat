@echo off
REM Wrapper para install-service.ps1 — executa elevado e com ExecutionPolicy Bypass.
REM Uso: install-service.bat [caminho-do-exe]
SETLOCAL

SET SCRIPT_DIR=%~dp0
SET PS_SCRIPT=%SCRIPT_DIR%install-service.ps1

IF NOT EXIST "%PS_SCRIPT%" (
    echo ERRO: nao encontrei %PS_SCRIPT%
    exit /b 1
)

IF "%~1"=="" (
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%PS_SCRIPT%"
) ELSE (
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%PS_SCRIPT%" -BinaryPath "%~1"
)

ENDLOCAL
exit /b %ERRORLEVEL%
