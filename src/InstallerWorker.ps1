$RepoUrl = $env:VST3_REPO_URL
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$OutputEncoding = [Console]::OutputEncoding
$env:GH_PROMPT_DISABLED = '1'
$env:GH_NO_UPDATE_NOTIFIER = '1'
$env:NO_COLOR = '1'

$ErrorActionPreference = 'Stop'

function Assert-LiveClosed {
    if (Get-Process | Where-Object { $_.ProcessName -match '^Ableton Live(?:\s|$)' }) {
        throw 'ABLETON|Ableton Live ist offen. Speichere dein Set, schließe Live und klicke erneut auf Installieren.'
    }
}

function Invoke-Gh {
    & $env:VST3_GH_EXE @args
    if ($LASTEXITCODE -ne 0) { throw "GitHub CLI fehlgeschlagen (Exitcode $LASTEXITCODE)." }
}

function Test-WindowsX64Plugin([string]$Path) {
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Path))
    try {
        if ($reader.BaseStream.Length -lt 64 -or $reader.ReadUInt16() -ne 0x5A4D) { return $false }
        $reader.BaseStream.Position = 60
        $header = $reader.ReadUInt32()
        if ($header -gt ($reader.BaseStream.Length - 6)) { return $false }
        $reader.BaseStream.Position = $header
        return ($reader.ReadUInt32() -eq 0x4550 -and $reader.ReadUInt16() -eq 0x8664)
    } finally { $reader.Dispose() }
}

function Find-Plugins([string]$Directory) {
    foreach ($item in Get-ChildItem -LiteralPath $Directory -Filter '*.vst3' -Recurse) {
        $parent = Split-Path -Parent $item.FullName
        if ($parent -match '[\\/][^\\/]+\.vst3(?:[\\/]|$)') { continue }
        $binary = $item.FullName
        if ($item.PSIsContainer) {
            $binary = Join-Path $item.FullName "Contents\x86_64-win\$($item.Name)"
        }
        if ((Test-Path -LiteralPath $binary -PathType Leaf) -and (Test-WindowsX64Plugin $binary)) { $item }
    }
}

try {
    Assert-LiveClosed
    if ($RepoUrl.Trim() -notmatch '^https://github\.com/([a-z0-9-]+)/([a-z0-9_.-]+)/?$') {
        throw 'Erwartet wird ein GitHub-Repo-Link wie https://github.com/therubyc/dvd-layer'
    }
    $repo = '{0}/{1}' -f $Matches[1], ($Matches[2] -replace '\.git$', '')
    if (($repo -split '/')[1] -in @('', '.', '..')) { throw 'Ungueltiger Repo-Name.' }

    $branch = Invoke-Gh api --hostname github.com "repos/$repo" --jq '.default_branch'
    $runs = Invoke-Gh run list -R "github.com/$repo" --branch $branch --status success --limit 10 --json databaseId,url,createdAt
    $runs = ($runs | ConvertFrom-Json) | Sort-Object createdAt -Descending
    $plugins = @()

    $temp = Join-Path ([IO.Path]::GetTempPath()) "github-vst3-$([guid]::NewGuid())"
    New-Item -ItemType Directory -Path $temp | Out-Null
    try {
        foreach ($run in $runs) {
            $names = @(Invoke-Gh api --hostname github.com --paginate "repos/$repo/actions/runs/$($run.databaseId)/artifacts?per_page=100" --jq '.artifacts[] | select(.expired == false) | .name')
            if (-not $names.Count) { continue }

            [Console]::WriteLine("Prüfe GitHub Actions Run $($run.databaseId) …")
            $download = Join-Path $temp "$($run.databaseId)"
            $artifactArgs = @(foreach ($name in $names) { "--name=$name" })
            Invoke-Gh run download $run.databaseId -R "github.com/$repo" --dir $download @artifactArgs

            $plugins = @(Find-Plugins $download)
            if (-not $plugins.Count -or $env:VST3_BATCH -eq '1') {
                foreach ($archive in Get-ChildItem -LiteralPath $download -Filter '*.zip' -File -Recurse) {
                    $unpacked = Join-Path $temp "zip-$([guid]::NewGuid())"
                    Add-Type -AssemblyName System.IO.Compression.FileSystem
                    try {
                        [IO.Compression.ZipFile]::ExtractToDirectory($archive.FullName, $unpacked)
                    } catch {
                        [Console]::WriteLine("ZIP übersprungen: $($archive.Name)")
                        continue
                    }
                    $plugins += @(Find-Plugins $unpacked)
                }
            }
            if ($plugins.Count) { break }
        }
        if (-not $plugins.Count) {
            throw 'Keine Windows-x64-VST3 in den letzten zehn erfolgreichen Runs des Standardbranches gefunden.'
        }

        $selectedPlugins = @($plugins[0])
        if ($plugins.Count -gt 1 -and $env:VST3_BATCH -eq '1') {
            $duplicates = @($plugins | Group-Object Name | Where-Object Count -gt 1)
            if ($duplicates.Count) {
                $conflicts = ($duplicates | ForEach-Object Name) -join ', '
                throw "Mehrere Artefakte enthalten dieselbe VST3 ($conflicts). Öffne dieses Repo einzeln, um den Build auszuwählen."
            }
            $selectedPlugins = $plugins
        } elseif ($plugins.Count -gt 1) {
            $items = @($plugins | ForEach-Object { $_.FullName.Substring($temp.Length + 1) })
            [Console]::WriteLine('CHOICE|' + (ConvertTo-Json -Compress -InputObject $items))
            $choice = 0
            if (-not [int]::TryParse([Console]::ReadLine(), [ref]$choice) -or
                $choice -lt 1 -or $choice -gt $plugins.Count) { throw 'Auswahl abgebrochen.' }
            $selectedPlugins = @($plugins[$choice - 1])
        }

        foreach ($plugin in $selectedPlugins) {
            Assert-LiveClosed
            $commonFiles = $env:CommonProgramW6432
            if (-not $commonFiles) { $commonFiles = $env:CommonProgramFiles }
            $target = Join-Path $commonFiles 'VST3'
            $destination = Join-Path $target $plugin.Name
            try {
                $staging = Join-Path $target ".github-vst3-$([guid]::NewGuid())"
                New-Item -ItemType Directory -Path $staging -Force | Out-Null
            } catch [System.UnauthorizedAccessException] {
                throw 'Kein Schreibzugriff auf den VST3-Systemordner.'
            }
            $stagedPlugin = Join-Path $staging $plugin.Name
            $backup = Join-Path $staging 'previous'
            try {
                Copy-Item -LiteralPath $plugin.FullName -Destination $stagedPlugin -Recurse
                Assert-LiveClosed
                if (Test-Path -LiteralPath $destination) { Move-Item -LiteralPath $destination -Destination $backup }
                try {
                    Move-Item -LiteralPath $stagedPlugin -Destination $destination
                } catch {
                    if (Test-Path -LiteralPath $backup) {
                        Move-Item -LiteralPath $backup -Destination $destination
                    }
                    throw
                }
                if (Test-Path -LiteralPath $backup) { Remove-Item -LiteralPath $backup -Recurse -Force }
            } finally {
                if (-not (Test-Path -LiteralPath $backup)) { Remove-Item -LiteralPath $staging -Recurse -Force }
            }
            [Console]::WriteLine("INSTALLED|$destination")
        }
    } finally {
        Remove-Item -LiteralPath $temp -Recurse -Force
    }
} catch {
    [Console]::Error.WriteLine('ERROR|' + $_.Exception.Message)
    exit 1
}



