#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$Program = (Join-Path (Split-Path $PSScriptRoot) 'GTA6存档资金工具.exe'),
    [string]$Sample = (Join-Path $PSScriptRoot '槽位回归样本.zip'),
    [string]$Image = (Join-Path (Split-Path $PSScriptRoot) 'format-data\ASAV-v2.bin'),
    [string]$PreviousProgram,
    [string]$PocketSampleRoot
)
$ErrorActionPreference = 'Stop'
$project = (Resolve-Path -LiteralPath (Split-Path $Program)).ProviderPath
$testHome = if ([IO.Path]::GetPathRoot($project) -eq 'D:\') { $project } else { 'D:\Codex输出\gtapc\双角色现金工具' }
$id = '.funds-regression-' + [Guid]::NewGuid().ToString('N')
$work = Join-Path $testHome $id
$slots = Join-Path $work 'slots'
$exe = Join-Path $work 'funds.exe'

function Require($condition, [string]$message) { if (!$condition) { throw $message } }
function Request([string]$command, [hashtable]$arguments = @{}, [switch]$ExpectError) {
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
    if ($ExpectError) {
        Require (!$reply.ok) "应拒绝的请求已执行：$command"
        return $reply.error
    }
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

    $fixed = $write.slot
    $unchanged = Fingerprint $slots $fixed
    $pin = Request setTestSlot @{expectedPin='';slotDir=$write.path;expectedSourceHash=$write.hash}
    Require ($pin.pin.StartsWith("$fixed/")) '固定槽记录不匹配。'
    $last = $write
    $names = @()
    foreach ($sampleWrite in @(
        @{from=$source; amount=@{checking=8763}},
        @{from=$list.slots.Where({$_.slotDir -eq $free.path})[0]; amount=@{checking=8763}},
        @{from=$source; amount=@{jason=2713}})) {
        $plan = Request list
        $prior = Request inspect @{slotDir=$last.path}
        Require ($plan.next.slot -eq $fixed -and !$plan.next.needsReview -and
            $prior.savedUnixSeconds -eq $plan.next.previousSavedUnixSeconds) '固定槽预览不匹配。'
        $last = Request create @{slotDir=$sampleWrite.from.slotDir;expectedSourceHash=$sampleWrite.from.hash;
            amounts=$sampleWrite.amount;expectedDestination=$plan.next.key;expectedPin=$plan.pin}
        $names += $last.backupName
        $exact = (Request backups @{name=$last.backupName}).rows
        Require ($exact.Count -eq 1 -and $exact[0].name -eq $last.backupName -and $exact[0].scope -eq 'profile') '快捷入口未命中本次备份。'
        $pair = Request previewBackup @{name=$last.backupName;scope='profile'}
        foreach ($k in $amounts.Keys) { Require ($pair.backup.wallets[$k].cash -eq $prior.wallets[$k].cash) "同名备份预览不符：$k" }
        Require ($pair.backup.completionPercent -eq $prior.completionPercent -and
            $last.slot -eq $fixed -and (Fingerprint $slots $fixed) -eq $unchanged) '固定槽复用影响其他进度。'
    }
    Require (($names | Sort-Object -Unique).Count -eq 3) '三次覆盖没有返回三个独立备份。'
    $previousPlan = Request list
    $previousRow = (Request backups @{name=$names[0]}).rows[0]
    $savedDir = Join-Path (Split-Path (Split-Path (Split-Path $last.backupPath))) $previousRow.name
    $savedVersion = Join-Path (Join-Path $savedDir (Split-Path (Split-Path $last.path) -Leaf)) $previousRow.version
    $gameRevision = Join-Path (Split-Path $last.path) ('v' + (1 + [uint64](Split-Path $last.path -Leaf).Substring(1)))
    Copy-Item -LiteralPath $savedVersion -Destination $gameRevision -Recurse
    $changed = Request list
    Require ($changed.next.needsReview -and $changed.next.previousTitle -eq $previousRow.title -and
        $changed.next.previousSavedUnixSeconds -eq $previousRow.savedUnixSeconds) '未显示游戏重存后的标题与时间。'
    $beforeReview = Fingerprint $slots
    $attempt = @{slotDir=$source.slotDir;expectedSourceHash=$source.hash;amounts=@{jason=2714};
        expectedDestination=$previousPlan.next.key;expectedPin=$changed.pin}
    $null = Request create $attempt -ExpectError
    $attempt.expectedDestination = $changed.next.key
    $null = Request create $attempt -ExpectError
    Require ((Fingerprint $slots) -eq $beforeReview) '核对前写入了存档。'
    $attempt.reviewedDestination = $changed.next.key
    $approved = Request create $attempt
    Require ($approved.slot -eq $fixed -and (Fingerprint $approved.backupPath) -eq (Fingerprint $savedVersion) -and
        (Fingerprint $slots $fixed) -eq $unchanged) '核对后未正确备份并写入同一槽。'
    $finalPin = (Request list).pin
    $null = Request setTestSlot @{clear=$true;expectedPin=$finalPin}
    $ordinary = Request list
    Require (!$ordinary.pin -and $ordinary.next.slot -ne $fixed) '解除固定后未恢复最旧手动档分配。'
    Write-Output '通过：连续三次固定槽写入、同名备份精确定位、游戏重存后重新核对及解除固定。'

    function Compare-Saves($a, $b) {
        Request compare @{firstDir=$a.slotDir;firstHash=$a.hash;slotDir=$b.slotDir;expectedSourceHash=$b.hash}
    }
    $start = $ordinary.slots | Where-Object slot -eq 'SARC0000'
    $baseline = Fingerprint $slots
    $self = Compare-Saves $start $start
    Require ($self.changes.Count -eq 0 -and @($self.editable | Where-Object name -eq '香烟').Count -eq 2 -and
        $self.missionB.state -eq 'completed' -and (Fingerprint $slots) -eq $baseline) '同档对比或只读检查失败。'
    $early = $ordinary.slots | Where-Object slot -eq 'SARC0007'
    $later = $ordinary.slots | Where-Object slot -eq 'SARC0008'
    $missionPair = Compare-Saves $early $later
    Require ($missionPair.missionA.state -eq 'unrecorded' -and $missionPair.missionB.state -eq 'completed') '任务完成记录与本任务计时未能交叉核对。'
    $cash = (Request inspect @{slotDir=$start.slotDir}).wallets
    $cig = $self.editable | Where-Object { $_.actor -eq 'jason' -and $_.name -eq '香烟' }
    $request = @{actor='jason';guid=$cig.guid;parent=$cig.parent;before=$cig.quantity;quantity=39}
    $itemArgs = @{slotDir=$start.slotDir;expectedSourceHash=$start.hash;item=$request}
    $null = Request createItem $itemArgs -ExpectError
    $targetSlot = $ordinary.slots | Where-Object slot -eq $fixed
    $targetBytes = Fingerprint $targetSlot.slotDir
    $otherBytes = Fingerprint $slots $fixed
    $null = Request setTestSlot @{expectedPin='';slotDir=$targetSlot.slotDir;expectedSourceHash=$targetSlot.hash}
    $plan = Request list
    $itemArgs.expectedPin = $plan.pin; $itemArgs.expectedDestination = $plan.next.key
    foreach ($invalid in 0,41,1.5) {
        $request.quantity = $invalid
        $null = Request createItem $itemArgs -ExpectError
    }
    $request.quantity = 39
    $request.parent = '1'
    $null = Request createItem $itemArgs -ExpectError
    $request.parent = $cig.parent
    Require ($baseline -eq (Fingerprint $slots)) '无效数量、容器或未固定槽的请求写入了存档。'
    $originalBackup = $null
    foreach ($value in 39,36) {
        $plan = Request list
        $request.quantity = $value
        $itemArgs.expectedPin = $plan.pin; $itemArgs.expectedDestination = $plan.next.key
        $written = Request createItem $itemArgs
        if (!$originalBackup) { $originalBackup = $written.backupName }
        $saved = @{slotDir=$written.path;hash=$written.hash}
        $diff = Compare-Saves $start $saved
        $changedStack = $diff.changes[0]
        Require ($diff.changes.Count -eq 1 -and $changedStack.actor -eq 'jason' -and $changedStack.guid -eq $cig.guid -and
            $changedStack.parent -eq $cig.parent -and $changedStack.before -eq $cig.quantity -and $changedStack.after -eq $value -and
            $diff.missionA.state -eq $diff.missionB.state) '物品增减、物品叠、另一角色或任务记录不符。'
        $savedCash = (Request inspect @{slotDir=$saved.slotDir}).wallets
        foreach ($k in $cash.Keys) { Require ($cash[$k].cash -eq $savedCash[$k].cash) "物品写入影响了金额：$k" }
        Require ($written.slot -eq $fixed -and (Fingerprint $slots $fixed) -eq $otherBytes) '物品写入影响了其他手动槽或自动档。'
        $request.before = $value; $itemArgs.slotDir = $saved.slotDir; $itemArgs.expectedSourceHash = $saved.hash
    }
    $backup = (Request backups @{name=$originalBackup}).rows[0]
    $undo = Restore-Row $backup
    Require ((Fingerprint $undo.path) -eq $targetBytes -and (Fingerprint $slots $fixed) -eq $otherBytes) '物品测试前备份未能逐文件还原。'
    Write-Output '通过：两档背包对比、任务记录、香烟增加和减少、三项资金、其他槽位、无效请求及原档逐文件还原。'

    if ($PocketSampleRoot) {
        $slots = Join-Path $work 'pocket-slots'
        [void][IO.Directory]::CreateDirectory($slots)
        foreach ($slotFolder in Get-ChildItem -LiteralPath $PocketSampleRoot -Directory -Filter 'SARC*') {
            if ($slotFolder.Name -match '^SARC00(?:0[0-9]|1[0-5])~[0-9a-f]{16}$') {
                Copy-Item -LiteralPath $slotFolder.FullName -Destination $slots -Recurse
            }
        }
        $all = Request list
        Require ($all.slots.Count -eq 16) '合并样本应包含 15 个手动槽和自动档。'
        $source = $null
        foreach ($s in $all.slots) {
            if ($s.slot -eq 'SARC0015') { continue }
            $self = Compare-Saves $s $s
            if ($self.editable.Count -eq 4 -and $self.wallets.checking.available -and $self.wallets.checking.max -ge 8765) {
                $source = $s; break
            }
        }
        Require $source '需要一份两位角色各有香烟、Zombix 且活期可修改的手动档。'
        $outside = Fingerprint $slots $source.slot
        $initialBytes = Fingerprint $source.slotDir
        function Find-Stack($report, $who, $name) {
            $matches = @($report.editable | Where-Object { $_.actor -eq $who -and $_.name -eq $name })
            Require ($matches.Count -eq 1) "物品叠不唯一：$who $name"
            return $matches[0]
        }
        function Edit-Stack($row, $to) {
            @{actor=$row.actor;item=$row.item;guid=$row.guid;parent=$row.parent;before=$row.quantity;quantity=$to}
        }
        $jc = Find-Stack $self 'jason' '香烟'
        $lc = Find-Stack $self 'lucia' '香烟'
        $jz = Find-Stack $self 'jason' 'Zombix'
        $lz = Find-Stack $self 'lucia' 'Zombix'
        Require ($jz.min -eq 1 -and $jz.max -eq 5 -and $lz.max -eq 5 -and $jc.guid -ne $lc.guid) '两位角色的物品范围或标识不符。'
        $itemValue = if ($jc.quantity -gt 1) { $jc.quantity - 1 } else { 2 }
        if ($PreviousProgram) { Copy-Item -LiteralPath $PreviousProgram -Destination $exe -Force }
        $null = Request setTestSlot @{expectedPin='';slotDir=$source.slotDir;expectedSourceHash=$source.hash}
        $plan = Request list
        $oldWrite = Request createItem @{slotDir=$source.slotDir;expectedSourceHash=$source.hash;expectedDestination=$plan.next.key;expectedPin=$plan.pin;
            item=@{actor='jason';guid=$jc.guid;parent=$jc.parent;before=$jc.quantity;quantity=$itemValue}}
        if ($PreviousProgram) { Copy-Item -LiteralPath $Program -Destination $exe -Force }
        $preview = Request previewBackup @{name=$oldWrite.backupName;scope='profile'}
        $delta = $preview.itemChanges
        Require ($delta.Count -eq 1 -and $delta[0].actor -eq 'jason' -and $delta[0].guid -eq $jc.guid -and
            $delta[0].before -eq $itemValue -and $delta[0].after -eq $jc.quantity) '旧备份的物品预览方向或角色错误。'
        $nativeBackupGroup = Split-Path (Split-Path $oldWrite.backupPath)
        $legacyGroup = Join-Path (Join-Path $work '覆盖前备份') $oldWrite.backupName
        Copy-Item -LiteralPath $nativeBackupGroup -Destination $legacyGroup -Recurse
        $legacyPreview = Request previewBackup @{name=$oldWrite.backupName;scope='legacy'}
        Require (($legacyPreview.itemChanges | ConvertTo-Json -Compress) -eq ($delta | ConvertTo-Json -Compress)) '旧目录格式备份与档案备份的物品预览不一致。'
        $undo = Request restore @{scope='profile';name=$oldWrite.backupName;expectedDestination=$preview.targetKey}
        Require ((Fingerprint $undo.path) -eq $initialBytes) '物品测试用的旧版备份还原失败。'

        $plan = Request list
        $source = $plan.slots | Where-Object slot -eq $source.slot
        $null = Request setTestSlot @{expectedPin=$plan.pin;slotDir=$source.slotDir;expectedSourceHash=$source.hash}
        $plan = Request list
        $argsForWrite = @{slotDir=$source.slotDir;expectedSourceHash=$source.hash;expectedPin=$plan.pin;expectedDestination=$plan.next.key}
        $argsForWrite.amounts = @{jason=2712;checking=8765}
        foreach ($key in @($argsForWrite.amounts.Keys)) { if ($argsForWrite.amounts[$key] -eq $self.wallets[$key].cash) { $argsForWrite.amounts[$key]-- } }
        $luciaTarget = if ($lc.quantity -gt 1) { $lc.quantity - 1 } else { 2 }
        $argsForWrite.items = @((Edit-Stack $lc $luciaTarget))
        $slotHash = Fingerprint $slots
        $backupsBefore = (Request backups).rows.Count
        foreach ($invalid in 0,6,1.5) {
            $bad = $argsForWrite.Clone()
            $bad.items = @($argsForWrite.items[0], (Edit-Stack $jz $invalid))
            $null = Request create $bad -ExpectError
        }
        $bad = $argsForWrite.Clone(); $bad.items = @($argsForWrite.items[0],$argsForWrite.items[0])
        $null = Request create $bad -ExpectError
        $bad = $argsForWrite.Clone(); $bad.amounts = @{checking=$self.wallets.checking.max + 1}
        $null = Request create $bad -ExpectError
        Require ((Fingerprint $slots) -eq $slotHash -and (Request backups).rows.Count -eq $backupsBefore) '无效组合产生了部分修改或多余备份。'
        $mixed = Request create $argsForWrite
        Require ($mixed.slot -eq $source.slot -and $mixed.changes.Count -eq 3 -and
            [uint64](Split-Path $mixed.path -Leaf).Substring(1) -eq (1 + [uint64](Split-Path $source.slotDir -Leaf).Substring(1)) -and
            (Request backups).rows.Count -eq $backupsBefore + 1) '合并请求没有恰好写入一个版本并建立一份备份。'
        $now = @{slotDir=$mixed.path;hash=$mixed.hash}
        $read = Compare-Saves $now $now
        Require ($read.wallets.jason.cash -eq $argsForWrite.amounts.jason -and $read.wallets.checking.cash -eq $argsForWrite.amounts.checking -and
            $read.wallets.lucia.cash -eq $self.wallets.lucia.cash -and (Find-Stack $read 'lucia' '香烟').quantity -eq $luciaTarget -and
            (Find-Stack $read 'jason' '香烟').quantity -eq $jc.quantity -and $read.missionB.state -eq $self.missionB.state) '合并写入的角色、金额或任务记录不符。'
        $mixedPreview = Request previewBackup @{scope='profile';name=$mixed.backupName}
        $rolledItem = @($mixedPreview.itemChanges | Where-Object guid -eq $lc.guid)
        Require ($rolledItem.Count -eq 1 -and $rolledItem[0].before -eq $luciaTarget -and $rolledItem[0].after -eq $lc.quantity) '合并备份未正确预览物品。'
        foreach ($targets in @(@{jason=2;lucia=4},@{jason=3;lucia=5},@{jason=1;lucia=2})) {
            $plan = Request list
            $edits = @(foreach ($who in 'jason','lucia') {
                $stack = Find-Stack $read $who 'Zombix'
                if ($stack.quantity -ne $targets[$who]) { Edit-Stack $stack $targets[$who] }
            })
            if ($edits.Count -gt 0) {
                $zSave = Request create @{slotDir=$now.slotDir;expectedSourceHash=$now.hash;expectedPin=$plan.pin;expectedDestination=$plan.next.key;items=$edits}
                $now = @{slotDir=$zSave.path;hash=$zSave.hash}; $read = Compare-Saves $now $now
            }
            foreach ($who in 'jason','lucia') {
                $got = Find-Stack $read $who 'Zombix'
                $orig = if ($who -eq 'jason') { $jz } else { $lz }
                Require ($got.quantity -eq $targets[$who] -and $got.guid -eq $orig.guid -and $got.parent -eq $orig.parent) 'Zombix 数量或角色物品叠不符。'
            }
        }
        $plan = Request list
        $finalRestore = Request restore @{scope='profile';name=$mixed.backupName;expectedDestination=$plan.next.key}
        Require ((Fingerprint $finalRestore.path) -eq $initialBytes -and (Fingerprint $slots $source.slot) -eq $outside) '合并还原或其他 15 个槽位的文件不符。'
        Write-Output '通过：旧备份物品预览、联合保存一个版本及一份备份、两角色 Zombix 独立增减、无效组合整批拒绝、全槽和原档逐文件校验。'
    }
} finally {
    $resolved = (Resolve-Path -LiteralPath $work).ProviderPath
    if ((Split-Path -Parent $resolved) -ne $testHome -or (Split-Path -Leaf $resolved) -ne $id) { throw '临时测试目录不匹配。' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
