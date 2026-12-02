<#
.SYNOPSIS
  Genera la versión de PIK lista para subir al servidor: API + app web en una sola carpeta.

.DESCRIPTION
  1. Compila la app web de Flutter en modo release, con API_URL vacío: la app llamará a la
     API en su mismo dominio (la API la sirve, ver Pik.Api/Services/AppWeb.cs).
  2. La copia a Pik.Api/app_web (ignorada por git).
  3. Publica la API (dotnet publish) en la carpeta de salida; app_web va incluida.

  En el servidor solo hay que configurar las variables de entorno (ver DESPLIEGUE.md) y
  correr:  dotnet Pik.Api.dll

.EXAMPLE
  .\publicar.ps1
  .\publicar.ps1 -Salida D:\pik_publicado
#>
param(
    [string]$Salida = (Join-Path $PSScriptRoot 'publicacion')
)

$ErrorActionPreference = 'Stop'

# Flutter: el del PATH, o el de D:\dev\flutter (no el SDK viejo de D:\src).
$flutter = Get-Command flutter -ErrorAction SilentlyContinue
if ($flutter) { $flutter = $flutter.Source } else { $flutter = 'D:\dev\flutter\bin\flutter.bat' }

$app = Join-Path $PSScriptRoot 'pik_app'
$api = Join-Path $PSScriptRoot 'Pik.Api'
$appWeb = Join-Path $api 'app_web'

Write-Host '1/3  Compilando la app web (release)...' -ForegroundColor Cyan
Push-Location $app
try {
    & $flutter build web --release '--dart-define=API_URL='
    if ($LASTEXITCODE -ne 0) { throw 'flutter build web falló.' }
} finally {
    Pop-Location
}

Write-Host '2/3  Copiando la app web a Pik.Api/app_web...' -ForegroundColor Cyan
if (Test-Path $appWeb) { Remove-Item $appWeb -Recurse -Force }
Copy-Item (Join-Path $app 'build\web') $appWeb -Recurse

Write-Host "3/3  Publicando la API en $Salida..." -ForegroundColor Cyan
dotnet publish $api -c Release -o $Salida
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish falló.' }

# Nunca deben ir en la publicación: la base, las fotos ni la configuración local.
foreach ($nombre in 'pik.db', 'pik.db-shm', 'pik.db-wal', 'almacenamiento', 'appsettings.Development.json') {
    $ruta = Join-Path $Salida $nombre
    if (Test-Path $ruta) { Remove-Item $ruta -Recurse -Force }
}

Write-Host ''
Write-Host "Listo: $Salida" -ForegroundColor Green
Write-Host 'Para probarlo aquí (como en el servidor):'
Write-Host "  cd `"$Salida`""
Write-Host '  $env:ASPNETCORE_ENVIRONMENT = "Production"; $env:ASPNETCORE_URLS = "http://localhost:8080"'
Write-Host '  $env:Jwt__Key = "<clave>"; $env:Almacenamiento__ClaveCifrado = "<clave>"'
Write-Host '  dotnet Pik.Api.dll      # y abre http://localhost:8080'
