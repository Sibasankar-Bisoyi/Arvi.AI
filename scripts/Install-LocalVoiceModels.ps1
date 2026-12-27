param([string]$ArtifactRoot = (Join-Path $PSScriptRoot '../artifacts'))
$ErrorActionPreference = 'Stop'
$local = [Environment]::GetFolderPath('LocalApplicationData')
if (![IO.Path]::IsPathRooted($local)) { throw 'Local application data is unavailable.' }
$target = Join-Path $local 'Arvi.AI/Models'
$sources = [ordered]@{
    Voice = 'stage5-voice/Models/Voice'
    SpeechRecognition = 'stage5-stt/Models/SpeechRecognition'
    SpeechSynthesis = 'stage5-tts/Models/SpeechSynthesis'
    SpeakerVerification = 'stage5-speaker/Models/SpeakerVerification'
}
foreach ($entry in $sources.GetEnumerator()) {
    $source = (Resolve-Path -LiteralPath (Join-Path $ArtifactRoot $entry.Value)).Path
    $destination = Join-Path $target $entry.Key
    foreach ($directory in @((Split-Path $target), $target, $destination)) {
        if ((Test-Path -LiteralPath $directory) -and
            (Get-Item -LiteralPath $directory).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw "Model directory links are unsupported: $directory"
        }
    }
    if (Test-Path -LiteralPath $destination) {
        Write-Warning "Keeping existing $destination. Use the app's model check before replacing any files."
        continue
    }
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    Copy-Item -LiteralPath $source -Destination $destination -Recurse
    Write-Output "Installed $($entry.Key): $destination"
}
Write-Output 'Use Settings > Microphone > Check local voice models to validate the pinned assets.'
