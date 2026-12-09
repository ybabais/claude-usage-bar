# Compile et installe « Claude Usage » pour Windows (icône dans la zone de notification).
param([switch]$BuildOnly)   # -BuildOnly : compile sans lancer ni installer (utilisé par GitHub Actions)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$src  = Split-Path -Parent $MyInvocation.MyCommand.Path
$dest = if ($BuildOnly) { Join-Path $src 'build' } else { Join-Path $env:LOCALAPPDATA 'ClaudeUsage' }
$ver  = '1.0.2903.40'   # Microsoft.Web.WebView2 (navigateur Edge intégré, utilisé pour la connexion à claude.ai)

Write-Host "-> Préparation..."
Get-Process ClaudeUsage -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
New-Item -ItemType Directory -Force -Path $dest | Out-Null

$pkg = Join-Path $dest "webview2-$ver"
if (-not (Test-Path (Join-Path $pkg 'lib'))) {
    Write-Host "-> Téléchargement du composant WebView2 depuis nuget.org..."
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $zip = Join-Path $env:TEMP "webview2-$ver.zip"
    Invoke-WebRequest "https://www.nuget.org/api/v2/package/Microsoft.Web.WebView2/$ver" -OutFile $zip -UseBasicParsing
    Expand-Archive $zip -DestinationPath $pkg -Force
    Remove-Item $zip -Force
}

$lib = Get-ChildItem (Join-Path $pkg 'lib') -Directory | Where-Object { $_.Name -like 'net4*' } | Sort-Object Name -Descending | Select-Object -First 1
if (-not $lib) { throw "Bibliothèques WebView2 introuvables dans le paquet." }
$arch = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64' -or $env:PROCESSOR_ARCHITEW6432 -eq 'ARM64') { 'win-arm64' }
        elseif ([Environment]::Is64BitOperatingSystem) { 'win-x64' } else { 'win-x86' }
Copy-Item (Join-Path $lib.FullName 'Microsoft.Web.WebView2.Core.dll'), (Join-Path $lib.FullName 'Microsoft.Web.WebView2.WinForms.dll') $dest -Force
Copy-Item (Join-Path $pkg "runtimes\$arch\native\WebView2Loader.dll") $dest -Force
New-Item -ItemType Directory -Force (Join-Path $dest 'i18n') | Out-Null
Copy-Item (Join-Path $src '..\i18n\*.json') (Join-Path $dest 'i18n') -Force

Write-Host "-> Compilation..."
$appVer = if ($env:VERSION) { $env:VERSION } else { '0.0.0' }
$buildInfo = Join-Path $dest 'BuildInfo.cs'
"namespace ClaudeUsage { static class BuildInfo { public const string Version = `"$appVer`"; } }" | Set-Content -Path $buildInfo -Encoding UTF8
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw ".NET Framework 4 introuvable (csc.exe)." }
$ico = Join-Path $src '..\assets\ClaudeUsage.ico'
$iconArg = if (Test-Path $ico) { "/win32icon:$ico" } else { "/nologo" }
& $csc /nologo /target:winexe /optimize+ /codepage:65001 $iconArg "/out:$dest\ClaudeUsage.exe" `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
    /r:System.Net.Http.dll /r:System.Web.Extensions.dll `
    "/r:$dest\Microsoft.Web.WebView2.Core.dll" "/r:$dest\Microsoft.Web.WebView2.WinForms.dll" `
    "$src\ClaudeUsage.cs" $buildInfo
if ($LASTEXITCODE -ne 0) { throw "La compilation a échoué (voir ci-dessus)." }

if ($BuildOnly) { Write-Host "OK : $dest\ClaudeUsage.exe"; return }

Write-Host "-> Lancement au démarrage de Windows activé"
Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'ClaudeUsage' -Value "`"$dest\ClaudeUsage.exe`""

Start-Process "$dest\ClaudeUsage.exe"
Write-Host ""
Write-Host "OK : Claude Usage est dans la zone de notification (en bas à droite, près de l'heure)."
Write-Host "  Si l'icône est cachée, clique sur la flèche ^ puis fais-la glisser dans la barre des tâches."
Write-Host "  Si tu n'es pas encore connecté, une fenêtre « Connexion à Claude » s'ouvre :"
Write-Host "  connecte-toi, elle se fermera toute seule."
