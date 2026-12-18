<#
.SYNOPSIS
  音声入力（CrispASR と Cohere Transcribe 2 Nano）のファイルを取得し、Serene が読む場所に置く。

.DESCRIPTION
  取得するもの（どちらもリポジトリには入れない）:
    - CrispASR v0.8.59 の Windows CPU 版（MIT）              約 10 MB
    - cohere-transcribe-2-nano-q6_k.gguf（Apache-2.0）      約 398 MB
  置き場所（既定）: %LOCALAPPDATA%\Serene\voice
    voice\crispasr\crispasr.exe
    voice\models\cohere-transcribe-2-nano-q6_k.gguf
  ダウンロードしたファイルは SHA256 を照合し、合わなければ置かない。
  読み上げに使う VOICEVOX ENGINE は取得しない。VOICEVOX を各自で入れて起動しておく（tools/voice/README.md）。

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File tools\voice\Get-VoiceModels.ps1
#>
param(
    [string]$Destination = (Join-Path $env:LOCALAPPDATA 'Serene\voice')
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$items = @(
    @{
        Name   = 'CrispASR v0.8.59 (Windows CPU)'
        Url    = 'https://github.com/CrispStrobe/CrispASR/releases/download/v0.8.59/crispasr-windows-x86_64-cpu.zip'
        Sha256 = 'E1E5ECB3E3BF11ABEDC8480A55238B98B39B2B9CF9CC60916DD550E4108A27DD'
        Kind   = 'zip'
        Target = 'crispasr'
    },
    @{
        Name   = 'Cohere Transcribe 2 Nano Q6_K (GGUF)'
        Url    = 'https://huggingface.co/cstr/cohere-transcribe-2.0-nano-GGUF/resolve/main/cohere-transcribe-2-nano-q6_k.gguf'
        Sha256 = '77919E89A45E898E34C73C91A2CECF1D7376FF7AED42422776596A3B3753A968'
        Kind   = 'file'
        Target = 'models\cohere-transcribe-2-nano-q6_k.gguf'
    }
)

New-Item -ItemType Directory -Force -Path $Destination | Out-Null
$work = Join-Path ([IO.Path]::GetTempPath()) ('serene-voice-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $work | Out-Null
try {
    foreach ($item in $items) {
        $target = Join-Path $Destination $item.Target
        if ($item.Kind -eq 'file' -and (Test-Path -LiteralPath $target) -and (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -eq $item.Sha256) {
            Write-Host "[済] $($item.Name) は取得済み: $target"
            continue
        }
        $archiveMarker = Join-Path $target '.archive.sha256'
        if ($item.Kind -eq 'zip' -and (Test-Path -LiteralPath (Join-Path $target 'crispasr.exe')) -and (Test-Path -LiteralPath $archiveMarker) -and ([IO.File]::ReadAllText($archiveMarker).Trim() -eq $item.Sha256)) {
            Write-Host "[済] $($item.Name) は取得済み: $target"
            continue
        }

        $download = Join-Path $work ([IO.Path]::GetFileName(([uri]$item.Url).AbsolutePath))
        Write-Host "[取得] $($item.Name) ..."
        Invoke-WebRequest -UseBasicParsing -Uri $item.Url -OutFile $download
        $hash = (Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash
        if ($hash -ne $item.Sha256) {
            throw "$($item.Name) の SHA256 が合いません（期待 $($item.Sha256)、実際 $hash）。置かずに止めます。"
        }
        Write-Host "      SHA256 一致"

        if ($item.Kind -eq 'zip') {
            $unpacked = Join-Path $work 'unpacked'
            Expand-Archive -LiteralPath $download -DestinationPath $unpacked -Force
            $exe = Get-ChildItem -LiteralPath $unpacked -Recurse -Filter 'crispasr.exe' | Select-Object -First 1
            if ($null -eq $exe) { throw 'zip の中に crispasr.exe がありません。' }
            New-Item -ItemType Directory -Force -Path $target | Out-Null
            Get-ChildItem -LiteralPath $exe.DirectoryName -Force | ForEach-Object {
                Copy-Item -LiteralPath $_.FullName -Destination $target -Recurse -Force
            }
            [IO.File]::WriteAllText($archiveMarker, $item.Sha256, [Text.UTF8Encoding]::new($false))
        }
        else {
            New-Item -ItemType Directory -Force -Path (Split-Path $target) | Out-Null
            Move-Item -LiteralPath $download -Destination $target -Force
        }
        Write-Host "      置き場所: $target"
    }
}
finally {
    Remove-Item -Recurse -Force -LiteralPath $work -ErrorAction SilentlyContinue
}

Write-Host ''
Write-Host '完了。settings.json の "voice" に inputEnabled: true を書くと、会話欄に「話す」ボタンが出ます（tools/voice/README.md）。'
