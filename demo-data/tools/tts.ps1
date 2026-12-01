param([Parameter(Mandatory = $true)][string]$JobsPath)
# Synthesizes each job to a WAV file using Windows OneCore voices via SAPI COM.
# Job format: [{ "text": "...", "voice": "Zhiwei", "rate": 0, "out": "C:\\path\\file.wav" }]
$ErrorActionPreference = 'Stop'
$jobs = Get-Content -Raw -Encoding UTF8 $JobsPath | ConvertFrom-Json

$category = New-Object -ComObject SAPI.SpObjectTokenCategory
$category.SetId('HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech_OneCore\Voices', $false)
$tokens = @($category.EnumerateTokens())

function Find-Voice([string]$name) {
    foreach ($t in $tokens) { if ($t.GetDescription() -like "*$name*") { return $t } }
    throw "Voice not found: $name"
}

foreach ($job in $jobs) {
    $voice = New-Object -ComObject SAPI.SpVoice
    $voice.Voice = Find-Voice $job.voice
    $voice.Rate = [int]$job.rate
    $format = New-Object -ComObject SAPI.SpAudioFormat
    $format.Type = 22  # SAFT22kHz16BitMono
    $stream = New-Object -ComObject SAPI.SpFileStream
    $stream.Format = $format
    $stream.Open($job.out, 3, $false)
    $voice.AudioOutputStream = $stream
    [void]$voice.Speak($job.text, 0)
    $stream.Close()
    Write-Output "ok $($job.out)"
}
