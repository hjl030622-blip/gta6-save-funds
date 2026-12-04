#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$Program = (Join-Path (Split-Path $PSScriptRoot) 'GTA6存档资金工具.exe'),
    [string]$Sample = (Join-Path $PSScriptRoot '槽位回归样本.zip'),
    [string]$Image = (Join-Path (Split-Path $PSScriptRoot) 'format-data\ASAV-v2.bin'),
    [string]$PreviousProgram
)
$ErrorActionPreference = 'Stop'
$project = (Resolve-Path -LiteralPath (Split-Path $Program)).ProviderPath
$testHome = if ([IO.Path]::GetPathRoot($project) -eq 'D:\') { $project } else { 'D:\Codex输出\gtapc\双角色现金工具' }
$id = '.funds-regression-' + [Guid]::NewGuid().ToString('N')
$work = Join-Path $testHome $id
$slots = Join-Path $work 'slots'
$exe = Join-Path $work 'funds.exe'

function Require($condition, [string]$message) { if (!$condition) { throw $message } }
function Request([string]$command, [hashtable]$arguments = @{}) {
    $arguments.root = $slots
    $arguments.image = (Resolve-Path -LiteralPath $Image).ProviderPath
    $inFile = Join-Path $work 'request.json'
    $outFile = Join-Path $work 'response.json'
    @{command=$command;args=$arguments} | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $inFile -Encoding utf8NoBOM
    if (Test-Path -LiteralPath $outFile) { [IO.File]::Delete($outFile) }
    $start = [Diagnostics.ProcessStartInfo]::new($exe)
    $start.UseShellExecute = $false
    foreach ($arg in @('--request',$inFile,$outFile)) { $start.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::Start($start)
    try { $process.WaitForExit() } finally { $process.Dispose() }
    $reply = Get-Content -LiteralPath $outFile -Raw | ConvertFrom-Json -AsHashtable
    Require $reply.ok $reply.error
    return $reply.result
}
function Fingerprint([string]$folder, [string]$skipSlot = '') {
    $hashes = [ordered]@{}
    foreach ($file in Get-ChildItem -LiteralPath $folder -File -Recurse | Sort-Object FullName) {
        $relative = [IO.Path]::GetRelativePath($folder, $file.FullName)
        if ($skipSlot -and $relative.StartsWith($skipSlot + '~')) { continue }
        $hashes[$relative] = (Get-FileHash -LiteralPath $file.FullName).Hash
    }
    return ($hashes | ConvertTo-Json -Compress)
}
function Write-Funds($source,$next,$amounts) {
    Request create @{slotDir=$source.slotDir;expectedSourceHash=$source.hash;expectedDestination=$next.key;amounts=$amounts}
}
function Restore-Row($row) {
    Request restore @{scope=$row.scope;name=$row.name;expectedDestination=$row.targetKey}
}

[void][IO.Directory]::CreateDirectory($slots)
try {
    $first = if ($PreviousProgram) { $PreviousProgram } else { $Program }
    Copy-Item -LiteralPath $first -Destination $exe
    $reader = Join-Path $project 'src\vendor-story'
    $cache = Join-Path $project 'format-reader.json.gz'
    if (Test-Path -LiteralPath $reader -PathType Container) {
        $sourceDir = [IO.Directory]::CreateDirectory((Join-Path $work 'src')).FullName
        Copy-Item -LiteralPath $reader -Destination $sourceDir -Recurse
    } elseif (Test-Path -LiteralPath $cache -PathType Leaf) {
        Copy-Item -LiteralPath $cache -Destination $work
    }
    [IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path -LiteralPath $Sample).ProviderPath, $slots)
    $list = Request list
    Require ($list.slots.Count -eq 15 -and !$list.next.previousTitle) '样本需包含自动档、14 个手动档及一个空槽。'
    $source = $list.slots | Where-Object slot -eq 'SARC0000'
    $before = Request inspect @{slotDir=$source.slotDir}
    Require ($before.wallets.lucia.cash -eq 0 -and $before.wallets.checking.cash -eq $before.wallets.checking.max) '空钱包或活期上限样本不匹配。'
    $initial = Fingerprint $slots
    $report = Request compatibility @{slotDir=$source.slotDir;expectedSourceHash=$source.hash}
    Require ($report.passed -and $initial -eq (Fingerprint $slots)) '兼容试写或源文件校验失败。'
    $amounts = @{jason=2712;lucia=3456;checking=8765}
    $free = Write-Funds $source $list.next $amounts
    Require (!$free.overwritten -and $initial -eq (Fingerprint $slots $free.slot)) '空槽保存影响了原有槽位。'
    $after = Request inspect @{slotDir=$free.path}
    foreach ($k in $amounts.Keys) { Require ($after.wallets[$k].cash -eq $amounts[$k]) "回读金额不符：$k" }
    Write-Output '通过：空钱包、活期上限、三项独立试写、三项一起写入空槽。'
    $history = @()
    foreach ($bank in 8764,8763) {
        $list = Request list
        $target = $list.slots | Where-Object slot -eq $list.next.slot
        $other = Fingerprint $slots $target.slot
        $history += @{slot=$target.slot;title=$target.title;hash=(Fingerprint $target.slotDir);save=(Request inspect @{slotDir=$target.slotDir})}
        $write = Write-Funds ($list.slots | Where-Object slotDir -eq $free.path) $list.next @{checking=$bank}
        Require ($write.overwritten -and $write.slot -eq $target.slot -and $other -eq (Fingerprint $slots $target.slot)) '满槽轮换影响了其他槽位。'
        Require ((Fingerprint $write.backupPath) -eq $history[-1].hash) '备份与被覆盖的版本不一致。'
        if ($PreviousProgram -and $history.Count -eq 1) { Copy-Item -LiteralPath $Program -Destination $exe -Force }
        $one = Request inspect @{slotDir=$write.path}
        Require ($one.wallets.jason.cash -eq 2712 -and $one.wallets.lucia.cash -eq 3456 -and $one.wallets.checking.cash -eq $bank) '只改活期时金额不符。'
    }
    Require ($history[0].slot -ne $history[1].slot) '连续两次未轮换最旧槽位。'
    $row = (Request backups).rows | Where-Object { $_.slot -eq $history[0].slot -and $_.title -eq $history[0].title } | Select-Object -First 1
    $other = Fingerprint $slots $row.slot
    $allBeforePreview = Fingerprint $slots
    $comparison = Request previewBackup @{scope=$row.scope;name=$row.name}
    Require ($allBeforePreview -eq (Fingerprint $slots) -and $comparison.targetKey -eq $row.targetKey) '备份对比写入了文件或选中了错误的版本。'
    foreach ($k in $amounts.Keys) {
        Require ($comparison.backup.wallets[$k].cash -eq $history[0].save.wallets[$k].cash) "备份对比金额错误：$k"
    }
    Require ($comparison.backup.completionPercent -eq $history[0].save.completionPercent -and
        $comparison.current.wallets.checking.cash -eq 8764) '当前槽位金额或剧情完成度对比错误。'
    $restored = Restore-Row $row
    Require ((Fingerprint $restored.path) -eq $history[0].hash -and $other -eq (Fingerprint $slots $row.slot)) '原槽还原后的文件不一致。'
    $reopened = Request inspect @{slotDir=$restored.path}
    foreach ($k in $amounts.Keys) { Require ($reopened.wallets[$k].cash -eq $comparison.backup.wallets[$k].cash) "还原后金额与预览不一致：$k" }
    Require (Test-Path -LiteralPath $restored.backupPath -PathType Container) '还原前的进度未备份。'
    Write-Output '通过：满槽连续覆盖、仅改活期、备份还原、其他手动槽和自动档逐文件校验。'
    if ($PreviousProgram) { Write-Output '通过：旧版生成备份，新版对比原槽、原位置还原并回读金额。' }
} finally {
    $resolved = (Resolve-Path -LiteralPath $work).ProviderPath
    if ((Split-Path -Parent $resolved) -ne $testHome -or (Split-Path -Leaf $resolved) -ne $id) { throw '临时测试目录不匹配。' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
