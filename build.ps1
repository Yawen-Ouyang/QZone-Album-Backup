param([string]$OutDir=(Join-Path $PSScriptRoot 'dist'))
$ErrorActionPreference='Stop'
$compiler="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (!(Test-Path -LiteralPath $compiler)) {throw '需要 .NET Framework 4.8 和 x64 C# 编译器'}
$version='1.0.2903.40'
$hash='EF128016DD1E51C59178C827ED5B8AA3322C57AFA8675D930F8109505542AD74'
$cache=Join-Path $PSScriptRoot '.packages'
$archive=Join-Path $cache "webview2-$version.zip"
New-Item -ItemType Directory -Path $OutDir,$cache -Force | Out-Null
$OutDir=(Resolve-Path -LiteralPath $OutDir).Path
if (!(Test-Path -LiteralPath $archive)){
    $url="https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$version/microsoft.web.webview2.$version.nupkg"
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $archive
}
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $hash) {throw 'WebView2 包的 SHA-256 校验失败'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip=[IO.Compression.ZipFile]::OpenRead($archive)
try {
    foreach($name in @('lib/net462/Microsoft.Web.WebView2.Core.dll','lib/net462/Microsoft.Web.WebView2.WinForms.dll','runtimes/win-x64/native/WebView2Loader.dll')){
        $entry=$zip.GetEntry($name)
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,(Join-Path $OutDir $entry.Name),$true)
    }
} finally {$zip.Dispose()}
$flags=@('/nologo','/utf8output','/optimize+','/platform:x64','/target:winexe',"/resource:$PSScriptRoot\Home.html,Home.html","/out:$OutDir\QQ空间备份.exe")
foreach($ref in @('System.Net.Http.dll','System.Web.Extensions.dll','System.Drawing.dll','System.Windows.Forms.dll',"$OutDir\Microsoft.Web.WebView2.Core.dll","$OutDir\Microsoft.Web.WebView2.WinForms.dll")){
    $flags+="/reference:$ref"
}
$files=@('App.cs','Backup.cs','Data.cs','Space.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
& $compiler @flags @files
if($LASTEXITCODE){throw '编译失败'}
Copy-Item -LiteralPath "$PSScriptRoot\WebView2-LICENSE.txt","$PSScriptRoot\WebView2-NOTICE.txt","$PSScriptRoot\README.md","$PSScriptRoot\使用说明.txt" -Destination $OutDir
Write-Host "编译完成 $OutDir"
