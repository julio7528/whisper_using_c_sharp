$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if (-not (Test-Path $csc)) {
    $csc = "C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe"
}

if (-not (Test-Path $csc)) {
    throw "csc.exe não encontrado."
}

$outDir = Join-Path $PSScriptRoot "bin"
if (-not (Test-Path $outDir)) {
    New-Item -ItemType Directory -Path $outDir | Out-Null
}

& $csc /nologo /target:exe /out:"$outDir\HybridLoopbackWhisper.exe" "$PSScriptRoot\HybridLoopbackWhisper.cs"

if ($LASTEXITCODE -ne 0) {
    throw "Falha na compilação."
}

Write-Host "Build concluído: $outDir\HybridLoopbackWhisper.exe"
