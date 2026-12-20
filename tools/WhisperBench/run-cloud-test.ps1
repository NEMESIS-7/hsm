# Compares this laptop's transcription with the cloud service saved in the app, on three excerpts of a recording.
# UPLOADS those excerpts to the cloud service. Never prints the key. Results go to <project>\cloud-test\.
param([string]$Recording = 'C:\Users\OMEN 16\OneDrive\Documents\Sound Recordings\Recording (3).m4a')

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$out = "$root\cloud-test"
New-Item -ItemType Directory -Force $out | Out-Null

$settings = Get-Content "$env:APPDATA\HsmProjector\settings.json" -Raw | ConvertFrom-Json
if (-not $settings.cloudSpeech.apiKey) {
    "No cloud key in the settings this window can see; nothing was uploaded." | Tee-Object "$out\results.txt"
    return
}

$kjv = Get-Content "$root\data\kjv.json" -Raw | ConvertFrom-Json
(45..47 | ForEach-Object { $kjv.'1samuel'.'17'."$_" }) -join ' ' | Set-Content "$out\truth_1sam17.txt" -Encoding utf8

$common = @("$root\data\whisper\ggml-large-v3-turbo-q5_0.bin", "$root\data\vosk-model-lgraph\vosk-model-en-us-0.22-lgraph", '--gpu', '1',
    '--file', $Recording, '--compare', '--only', 'H,R,X,Y', '--cloud')
$noise = 'WARNING|ggml_|whisper_|LOG '

& {
    '== three excerpts of 90 s (minutes 16, 35, 62)'
    dotnet run -c Release --project $PSScriptRoot -- @common --at 960,2100,3720 --len 90 --outdir "$out\texts" 2>&1 |
        Where-Object { "$_" -notmatch $noise }
    '== known words: 1 Samuel 17:45-47, 60 s from minute 62'
    dotnet run -c Release --project $PSScriptRoot -- @common --at 3720 --len 60 --truth "$out\truth_1sam17.txt" 2>&1 |
        Where-Object { "$_" -notmatch $noise }
    '== finished'
} | Tee-Object "$out\results.txt"
