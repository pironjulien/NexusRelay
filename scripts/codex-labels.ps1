# Regenerates native\CodexLabels.json from the Codex desktop app installed on this PC: every translation of the few
# interface labels the relay reads to wake Codex (new chat in a project, project selector, sidebar, archive, mode).
# Codex ships one table of translated texts per language, in the same order for every language; the labels are found
# by their French text and read at the same position in each language. Run it after a Codex update that renames one
# of these labels (a missing label fails the script), then run test.ps1.
[CmdletBinding()]
param([string]$Output = (Join-Path $PSScriptRoot '..\native\CodexLabels.json'))
$ErrorActionPreference = 'Stop'

# Key = French text in Codex, English default (not in the tables: it lives in the app's code).
$labels = [ordered]@{
    newChatIn     = 'Démarrer un nouveau chat dans {folder}', 'Start new chat in {folder}'
    newChat       = 'Nouveau chat', 'New chat'
    changeProject = 'Changer de projet : {projectName}', 'Change project: {projectName}'
    showSidebar   = 'Afficher la barre latérale', 'Show sidebar'
    hideSidebar   = 'Masquer la barre latérale', 'Hide sidebar'
    archiveChat   = 'Archiver le chat', 'Archive chat'
    archive       = 'Archiver', 'Archive'
    switchMode    = 'Changer de mode, mode actuel : {mode}', 'Switch mode, current mode: {mode}'
}
# Key = Codex's message id, English default: labels found by their id in the key list Codex ships beside its tables
# (locales\keys.<key set>.json), for labels Codex does not translate in every language (a language without it shows
# the English default, which is always kept; an id missing from the key list, translated nowhere, keeps it alone).
$labelIds = [ordered]@{
    # Codex 26.1209: the project menu of the composer replaces the clear-project button.
    clearProject = 'composer.localCwdDropdown.clearProject', "Don't work in a project"
    # Codex 26.1209: the sidebar toggle reads "Pin sidebar" while a collapsed sidebar is shown as a preview.
    pinSidebar   = 'app.sidebar.pinPreview', 'Pin sidebar'
    # Codex 26.1209: Settings replaces the app's sidebar; a wake leaves it by its back button and opens it again from the
    # application menu (Settings, or Settings… in the command menu).
    settingsBack = 'settings.nav.back', 'Back to app'
    openSettings = 'codex.command.settings', 'Settings'
    openSettingsMenu = 'codex.commandMenuTitle.settings', 'Settings…'
}

$package = Get-AppxPackage | Where-Object Name -eq 'OpenAI.Codex' | Sort-Object { [version]$_.Version } | Select-Object -Last 1
if (-not $package) { throw 'The Codex desktop app (OpenAI.Codex) is not installed on this PC.' }
# Codex 26.1209 moved its interface (and its language tables) from app.asar to webview.asar.
$archive = @('webview.asar', 'app.asar') | ForEach-Object { Join-Path $package.InstallLocation "app\resources\$_" } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $archive) { throw "No Codex interface archive in $($package.InstallLocation)." }

$file = [IO.File]::OpenRead($archive)
try {
    $reader = [IO.BinaryReader]::new($file)
    $null = $reader.ReadUInt32(); $headerSize = $reader.ReadUInt32(); $null = $reader.ReadUInt32()
    $index = [Text.Encoding]::UTF8.GetString($reader.ReadBytes([int]$reader.ReadUInt32()))
    $start = 8 + $headerSize
    $tables = [ordered]@{}
    # <language>.keys.<key set>.<content>: only the languages sharing the French key set have the same order. A
    # language with its own key set (hi-Latn, a shorter table) cannot be read by position: skipped and named.
    $entries = [regex]::Matches($index, '"([A-Za-z0-9-]+)\.keys\.([0-9a-f]+)\.[0-9a-f]+\.json\.codex-gzip":\{"size":(\d+),"offset":"(\d+)"')
    $keySet = ($entries | Where-Object { $_.Groups[1].Value -eq 'fr-FR' }).Groups[2].Value
    $skipped = @($entries | Where-Object { $_.Groups[2].Value -ne $keySet } | ForEach-Object { $_.Groups[1].Value })
    foreach ($entry in $entries | Where-Object { $_.Groups[2].Value -eq $keySet }) {
        $file.Position = $start + [long]$entry.Groups[4].Value
        $packed = [IO.MemoryStream]::new($reader.ReadBytes([int]$entry.Groups[3].Value))
        $text = [IO.StreamReader]::new([IO.Compression.GZipStream]::new($packed, [IO.Compression.CompressionMode]::Decompress), [Text.Encoding]::UTF8).ReadToEnd()
        $tables[$entry.Groups[1].Value] = ConvertFrom-Json $text -NoEnumerate
    }
    # The message ids of that key set, in the tables' order.
    $keyList = [regex]::Match($index, '"keys\.' + $keySet + '\.json\.codex-gzip":\{"size":(\d+),"offset":"(\d+)"')
    if (-not $keyList.Success) { throw "No key list for the key set $keySet in $archive." }
    $file.Position = $start + [long]$keyList.Groups[2].Value
    $packed = [IO.MemoryStream]::new($reader.ReadBytes([int]$keyList.Groups[1].Value))
    $ids = ConvertFrom-Json ([IO.StreamReader]::new([IO.Compression.GZipStream]::new($packed, [IO.Compression.CompressionMode]::Decompress), [Text.Encoding]::UTF8).ReadToEnd()) -NoEnumerate
}
finally { $file.Dispose() }

$french = $tables['fr-FR']
if (-not $french) { throw "No French table in $archive." }
$result = [ordered]@{ source = "OpenAI.Codex $($package.Version)"; languages = $tables.Count + 1; skipped = $skipped }
foreach ($key in $labels.Keys) {
    $anchor, $english = $labels[$key]
    $positions = @(for ($i = 0; $i -lt $french.Count; $i++) { if ($french[$i] -is [string] -and ($french[$i] -replace '[  ]', ' ') -ceq $anchor) { $i } }) # French puts a no-break space before a colon.
    if ($positions.Count -eq 0) { throw "Codex no longer has the label '$anchor' ($key): update this script's table." }
    $texts = [Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
    $null = $texts.Add($english)
    foreach ($table in $tables.Values) {
        if ($table.Count -ne $french.Count) { throw 'The language tables no longer have the same length.' }
        foreach ($i in $positions) { if ($table[$i] -is [string] -and $table[$i].Trim().Length -gt 0) { $null = $texts.Add($table[$i].Trim()) } }
    }
    $variable = [regex]::Match($anchor, '\{\w+\}').Value
    if ($variable) {
        # A template whose translation dropped or duplicated its variable cannot name a project: left out.
        $kept = @($texts | Where-Object { [regex]::Matches($_, [regex]::Escape($variable)).Count -eq 1 -and $_.Replace($variable, '').Trim().Length -gt 0 })
        $result[$key] = @($kept | ForEach-Object { $_.Replace($variable, '{name}') })
    }
    else { $result[$key] = @($texts) }
}
if ($ids.Count -ne $french.Count) { throw 'The key list and the language tables no longer have the same length.' }
foreach ($key in $labelIds.Keys) {
    $id, $english = $labelIds[$key]
    $texts = [Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
    $null = $texts.Add($english)
    $i = [Array]::IndexOf([object[]]$ids, $id)
    if ($i -ge 0) { foreach ($table in $tables.Values) { if ($table[$i] -is [string] -and $table[$i].Trim().Length -gt 0) { $null = $texts.Add($table[$i].Trim()) } } }
    $result[$key] = @($texts)
}
$json = ($result | ConvertTo-Json -Depth 4) -replace "`r`n", "`n"
[IO.File]::WriteAllText([IO.Path]::GetFullPath($Output), $json + "`n", [Text.UTF8Encoding]::new($false))
"{0}: {1} languages, {2}" -f [IO.Path]::GetFullPath($Output), $result.languages, ((@($labels.Keys) + @($labelIds.Keys) | ForEach-Object { "$_=$($result[$_].Count)" }) -join ' ')
