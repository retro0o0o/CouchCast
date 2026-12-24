# Builds CouchCast.apk without Gradle, using only the Android SDK build tools and a JDK.
param(
    [string]$Sdk = $(if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { Join-Path $env:LOCALAPPDATA 'Android\Sdk' }),
    [string]$BuildTools = '34.0.0',
    [string]$Platform = 'android-34'
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$bt = Join-Path $Sdk "build-tools\$BuildTools"
$jar = Join-Path $Sdk "platforms\$Platform\android.jar"
$out = Join-Path $PSScriptRoot 'build'
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force "$out\gen", "$out\classes", "$out\dex" | Out-Null

function Invoke-Tool([string]$exe, [string[]]$toolArgs) {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'   # tools print notes on stderr; only the exit code matters
    try { & $exe @toolArgs 2>&1 | ForEach-Object { "$_" } | Where-Object { $_ -notmatch 'restricted method|System::load|native-access|Restricted methods|deprecated API|-Xlint' } }
    finally { $ErrorActionPreference = $prev }
    if ($LASTEXITCODE -ne 0) { throw "$([IO.Path]::GetFileName($exe)) failed (exit $LASTEXITCODE)" }
}

Write-Host '1/6 Compiling resources'
Invoke-Tool "$bt\aapt2.exe" @('compile', '--dir', 'res', '-o', "$out\res.zip")

Write-Host '2/6 Linking manifest and resources'
Invoke-Tool "$bt\aapt2.exe" @('link', '-o', "$out\base.apk", '-I', $jar, '--manifest', 'AndroidManifest.xml', '--java', "$out\gen", "$out\res.zip")

Write-Host '3/6 Compiling Java'
$sources = @(Get-ChildItem -Recurse -Filter *.java src, "$out\gen" | ForEach-Object FullName)
Invoke-Tool 'javac' (@('--release', '11', '-encoding', 'UTF-8', '-nowarn', '-Xlint:-options', '-cp', $jar, '-d', "$out\classes") + $sources)

Write-Host '4/6 Converting to DEX'
$classes = @(Get-ChildItem -Recurse -Filter *.class "$out\classes" | ForEach-Object FullName)
Invoke-Tool "$bt\d8.bat" (@('--release', '--min-api', '26', '--lib', $jar, '--output', "$out\dex") + $classes)

Write-Host '5/6 Packaging'
Copy-Item "$out\base.apk" "$out\unsigned.apk"
Push-Location "$out\dex"
try { Invoke-Tool "$bt\aapt.exe" @('add', "$out\unsigned.apk", 'classes.dex') | Out-Null } finally { Pop-Location }
Invoke-Tool "$bt\zipalign.exe" @('-f', '-p', '4', "$out\unsigned.apk", "$out\aligned.apk")

Write-Host '6/6 Signing'
$ksDir = Join-Path $PSScriptRoot 'keystore'
$ks = Join-Path $ksDir 'couchcast.jks'
$pwFile = Join-Path $ksDir 'password.txt'
if (-not (Test-Path $ks)) {
    New-Item -ItemType Directory -Force $ksDir | Out-Null
    $pw = -join ((48..57) + (65..90) + (97..122) | Get-Random -Count 24 | ForEach-Object { [char]$_ })
    Set-Content -Path $pwFile -Value $pw -Encoding ascii -NoNewline
    Invoke-Tool 'keytool' @('-genkeypair', '-keystore', $ks, '-alias', 'couchcast', '-keyalg', 'RSA', '-keysize', '2048',
        '-validity', '10000', '-storepass', $pw, '-keypass', $pw, '-dname', 'CN=CouchCast')
}
$pw = (Get-Content $pwFile -Raw).Trim()
$apk = Join-Path $PSScriptRoot '..\CouchCast-TV.apk'
Invoke-Tool "$bt\apksigner.bat" @('sign', '--ks', $ks, '--ks-key-alias', 'couchcast', '--ks-pass', "pass:$pw", '--key-pass', "pass:$pw", '--out', $apk, "$out\aligned.apk")
Invoke-Tool "$bt\apksigner.bat" @('verify', $apk)
Write-Host ("Done: " + (Resolve-Path $apk) + "  (" + [math]::Round((Get-Item $apk).Length / 1KB) + " KB)")
