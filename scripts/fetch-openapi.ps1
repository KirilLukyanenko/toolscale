# Downloads the GitHub OpenAPI description at a pinned commit and stores it gzipped in data/github-openapi.
param(
    [string]$Commit = "b92256ce46b5b43d8b43e016c9a8158167a23b0a",
    [string]$Version = "2026-03-10"
)
$ErrorActionPreference = "Stop"
$name = "api.github.com.$Version.json"
$url = "https://raw.githubusercontent.com/github/rest-api-description/$Commit/descriptions/api.github.com/$name"
$dir = Join-Path $PSScriptRoot "..\data\github-openapi"
$json = Join-Path $dir $name
Invoke-WebRequest -Uri $url -OutFile $json
Write-Host "sha256 $((Get-FileHash $json -Algorithm SHA256).Hash.ToLowerInvariant())"
$in = [IO.File]::OpenRead($json)
$out = [IO.File]::Create("$json.gz")
$gz = New-Object IO.Compression.GZipStream($out, [IO.Compression.CompressionLevel]::Optimal)
$in.CopyTo($gz); $gz.Dispose(); $out.Dispose(); $in.Dispose()
Remove-Item $json
Write-Host "wrote $json.gz"
