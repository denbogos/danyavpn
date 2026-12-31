function Get-DanyaGeoDir([string]$CoreDir) {
    $pointer = Join-Path $CoreDir 'geo-active.txt'
    if ([IO.File]::Exists($pointer)) {
        $stream = [IO.File]::Open($pointer, 'Open', 'Read', ([IO.FileShare]::Read -bor [IO.FileShare]::Delete))
        try {
            $reader = [IO.StreamReader]::new($stream)
            try { $generation = $reader.ReadToEnd().Trim() } finally { $reader.Dispose() }
        } finally { $stream.Dispose() }
        if ($generation -cmatch '^v[0-9a-f]{32}$') {
            $directory = Join-Path $CoreDir "geo-sets/$generation"
            if ([IO.File]::Exists((Join-Path $directory 'geoip.dat')) -and
                [IO.File]::Exists((Join-Path $directory 'geosite.dat'))) { return $directory }
        }
    }
    if ([IO.File]::Exists((Join-Path $CoreDir 'geoip.dat')) -and
        [IO.File]::Exists((Join-Path $CoreDir 'geosite.dat'))) { return $CoreDir }
    throw 'Комплект geoip.dat и geosite.dat отсутствует.'
}

function Publish-DanyaGeoPair([string]$CandidateDir, [string]$CoreDir, [string]$SourceTag = '') {
    $generation = 'v' + [Guid]::NewGuid().ToString('N')
    $directory = Join-Path $CoreDir "geo-sets/$generation"
    $pointer = Join-Path $CoreDir 'geo-active.txt'
    $pending = Join-Path $CoreDir "geo-active.$generation.pending"
    $lockPath = Join-Path $CoreDir '.xray-update.lock'
    $lock = [IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'None')
    try {
        $previous = Get-DanyaGeoDir $CoreDir
        [void][IO.Directory]::CreateDirectory($directory)
        foreach ($name in 'geoip.dat', 'geosite.dat') {
            $source = Join-Path $CandidateDir $name
            $destination = Join-Path $directory $name
            [IO.File]::Copy($source, $destination)
            $file = [IO.File]::Open($destination, 'Open', 'ReadWrite', 'Read')
            try { $file.Flush($true) } finally { $file.Dispose() }
            if ((Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $destination).Hash) {
                throw "Контрольная сумма сохранённого файла $name не совпала."
            }
        }
        if ($SourceTag) {
            [IO.File]::WriteAllText((Join-Path $directory 'geo-source.txt'), $SourceTag.Trim().ToLowerInvariant())
        }

        $file = [IO.File]::Open($pending, 'CreateNew', 'Write', 'None')
        try {
            $bytes = [Text.Encoding]::UTF8.GetBytes($generation)
            $file.Write($bytes, 0, $bytes.Length)
            $file.Flush($true)
        } finally { $file.Dispose() }

        [IO.File]::Move($pending, $pointer, $true)
        Prune-DanyaGeoSets $CoreDir 2
        return $previous
    } finally {
        Remove-Item -LiteralPath $pending -Force -ErrorAction SilentlyContinue
        $lock.Dispose()
    }
}

function Prune-DanyaGeoSets([string]$CoreDir, [int]$Keep = 2) {
    $setsRoot = Join-Path $CoreDir 'geo-sets'
    if (-not [IO.Directory]::Exists($setsRoot)) { return }
    $active = $null
    try { $active = [IO.Path]::GetFullPath((Get-DanyaGeoDir $CoreDir)) } catch { }
    $dirs = @(Get-ChildItem -LiteralPath $setsRoot -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -cmatch '^v[0-9a-f]{32}$' } |
        Sort-Object LastWriteTimeUtc -Descending)
    $kept = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    if ($active -and $active.StartsWith([IO.Path]::GetFullPath($setsRoot), [StringComparison]::OrdinalIgnoreCase)) {
        [void]$kept.Add($active)
    }
    foreach ($d in $dirs) {
        if ($kept.Count -ge $Keep) { break }
        [void]$kept.Add([IO.Path]::GetFullPath($d.FullName))
    }
    foreach ($d in $dirs) {
        if (-not $kept.Contains([IO.Path]::GetFullPath($d.FullName))) {
            Remove-Item -LiteralPath $d.FullName -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

function Rollback-DanyaGeoPair([string]$CoreDir) {
    $setsRoot = Join-Path $CoreDir 'geo-sets'
    if (-not [IO.Directory]::Exists($setsRoot)) { throw 'Нет предыдущего комплекта баз для отката.' }
    $lockPath = Join-Path $CoreDir '.xray-update.lock'
    $lock = [IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'None')
    try {
        $activePath = $null
        try { $activePath = [IO.Path]::GetFullPath((Get-DanyaGeoDir $CoreDir)) } catch { }
        $prev = Get-ChildItem -LiteralPath $setsRoot -Directory -ErrorAction SilentlyContinue |
            Where-Object {
                $_.Name -cmatch '^v[0-9a-f]{32}$' -and
                [IO.Path]::GetFullPath($_.FullName) -ne $activePath -and
                [IO.File]::Exists((Join-Path $_.FullName 'geoip.dat')) -and
                [IO.File]::Exists((Join-Path $_.FullName 'geosite.dat'))
            } |
            Sort-Object LastWriteTimeUtc -Descending |
            Select-Object -First 1
        if (-not $prev) { throw 'Нет предыдущего комплекта баз для отката.' }

        $generation = $prev.Name
        $pointer = Join-Path $CoreDir 'geo-active.txt'
        $pending = Join-Path $CoreDir "geo-active.$generation.pending"
        try {
            $file = [IO.File]::Open($pending, 'CreateNew', 'Write', 'None')
            try {
                $bytes = [Text.Encoding]::UTF8.GetBytes($generation)
                $file.Write($bytes, 0, $bytes.Length)
                $file.Flush($true)
            } finally { $file.Dispose() }
            [IO.File]::Move($pending, $pointer, $true)
        } finally {
            Remove-Item -LiteralPath $pending -Force -ErrorAction SilentlyContinue
        }
        return $generation
    } finally {
        $lock.Dispose()
    }
}
