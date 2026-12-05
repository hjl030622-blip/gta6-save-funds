#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$NodePath = 'C:\Program Files\nodejs\node.exe',
    [string]$NodeLicense
)

$ErrorActionPreference = 'Stop'
$src = $PSScriptRoot
$project = [IO.Path]::GetDirectoryName($src)
$releaseVersion = (Get-Content -LiteralPath (Join-Path $project 'VERSION') -Raw).Trim()
if ($releaseVersion -notmatch '^\d+\.\d+\.\d+$') { throw 'VERSION 需要使用三段正式版本号。' }
$nodeFile = Get-Item -LiteralPath $NodePath
$version = $nodeFile.VersionInfo.ProductVersion
if ($nodeFile.VersionInfo.ProductName -ne 'Node.js' -or $version -notmatch '^\d+\.\d+\.\d+$') {
    throw "请选择正式版 Windows Node.js 运行时。"
}
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$target = Join-Path $project 'GTA6存档资金工具.exe'
$stage = Join-Path $project ('.cash-build-' + [guid]::NewGuid().ToString('N'))
$oldTemp = $env:TEMP
$oldTmp = $env:TMP
[void][IO.Directory]::CreateDirectory($stage)
try {
    $env:TEMP = $env:TMP = $stage
    $bundle = Join-Path $stage 'payload.zip'
    $stream = [IO.File]::Open($bundle, [IO.FileMode]::CreateNew)
    try {
        $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
        try {
            function Add-BundleFile([string]$file, [string]$name) {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                    $archive, $file, $name.Replace('\', '/'), [IO.Compression.CompressionLevel]::Optimal)
            }
            Add-BundleFile $nodeFile.FullName 'node.exe'
            if (!$NodeLicense) {
                $NodeLicense = Join-Path $stage 'LICENSE-node.txt'
                $licenseUrl = "https://raw.githubusercontent.com/nodejs/node/v$version/LICENSE"
                Invoke-WebRequest -Uri $licenseUrl -OutFile $NodeLicense -TimeoutSec 30
            }
            if ((Get-Item -LiteralPath $NodeLicense).Length -lt 1000) { throw 'Node.js 许可文件不完整。' }
            Add-BundleFile $NodeLicense 'LICENSE-node.txt'
            foreach ($name in 'wallet.cjs','checking.cjs','inventory.cjs','append-rows.cjs','story-io.cjs','worker.cjs','bootstrap.cjs','reader-files.json') {
                Add-BundleFile (Join-Path $src $name) $name
            }
        } finally { $archive.Dispose() }
    } finally { $stream.Dispose() }

    $candidate = Join-Path $stage 'GTA6现金测试工具.exe'
    $info = Join-Path $stage 'VersionInfo.cs'
    [IO.File]::WriteAllText($info, "[assembly: System.Reflection.AssemblyVersion(""$releaseVersion.0"")]")
    $compilerArgs = @('/nologo','/target:winexe','/platform:x64','/optimize+','/langversion:5','/codepage:65001',
        '/reference:System.dll','/reference:System.Core.dll','/reference:System.Windows.Forms.dll',
        '/reference:System.Drawing.dll','/reference:System.Web.Extensions.dll',
        '/reference:System.IO.Compression.dll',"/resource:$bundle,CashPayload","/out:$candidate",
        $info,(Join-Path $src 'CashForm.cs'),(Join-Path $src 'InventoryDialog.cs'),(Join-Path $src 'BackupDialog.cs'),(Join-Path $src 'ReleaseUpdater.cs'),(Join-Path $src 'Runner.cs'))
    & $compiler @compilerArgs
    if ($LASTEXITCODE -ne 0) { throw "C# 编译失败，退出码 $LASTEXITCODE。" }
    [IO.File]::Move($candidate, $target, $true)
    Get-Item -LiteralPath $target | Select-Object FullName,Length
} finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
    $resolved = (Resolve-Path -LiteralPath $stage).ProviderPath
    if ([IO.Path]::GetDirectoryName($resolved) -ne $project -or [IO.Path]::GetFileName($resolved) -notmatch '^\.cash-build-[0-9a-f]{32}$') {
        throw "无法确认构建临时目录：$resolved"
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
