param([Parameter(Mandatory = $true)][string]$JobsPath)
# Fast batch TTS using Windows OneCore voices (reuses SpVoice + token lookup).
$ErrorActionPreference = 'Stop'
$jobs = Get-Content -Raw -Encoding UTF8 $JobsPath | ConvertFrom-Json

$category = New-Object -ComObject SAPI.SpObjectTokenCategory
$category.SetId('HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech_OneCore\Voices', $false)
$tokens = @{}
foreach ($t in @($category.EnumerateTokens())) {
    foreach ($name in @('Zhiwei', 'Yating', 'Hanhan')) {
        if ($t.GetDescription() -like "*$name*") { $tokens[$name] = $t }
    }
}

$voice = New-Object -ComObject SAPI.SpVoice
$format = New-Object -ComObject SAPI.SpAudioFormat
$format.Type = 22  # SAFT22kHz16BitMono

foreach ($job in $jobs) {
    $voice.Voice = $tokens[$job.voice]
    $voice.Rate = [int]$job.rate
    $stream = New-Object -ComObject SAPI.SpFileStream
    $stream.Format = $format
    $stream.Open($job.out, 3, $false)
    $voice.AudioOutputStream = $stream
    [void]$voice.Speak($job.text, 0)
    $stream.Close()
}
Write-Output "synthesized $($jobs.Count) clips"
