# Local build: .\tools\release.ps1 -Version 0.1.0
# Draft: add -UploadDraft after pushing the matching public tag.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [switch]$UploadDraft,
    [string]$Iscc
)
$ErrorActionPreference = 'Stop'
function Invoke-Checked([string]$Program) {
    & $Program @args
    if ($LASTEXITCODE -ne 0) { throw "$Program exited with $LASTEXITCODE" }
}

Push-Location (Split-Path $PSScriptRoot)
try {
    if (!$Iscc) {
        $Iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
                  "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") |
            Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        if (!$Iscc) { $Iscc = (Get-Command ISCC.exe).Source }
    }
    $repo = 'rumata-ap/OpenCS'
    $tag = "v$Version"
    if ($UploadDraft) {
        Invoke-Checked git fetch --no-tags "https://github.com/$repo.git" "refs/tags/$tag"
        $sha = Invoke-Checked git rev-parse 'FETCH_HEAD^{commit}'
    } else {
        $sha = Invoke-Checked git rev-parse HEAD
    }
    $out = Join-Path $PWD "artifacts\releases\$tag-$($sha.Substring(0,8))-$([guid]::NewGuid().ToString('N').Substring(0,8))"
    $src = "$out\source"
    $app = "$out\app"
    New-Item -ItemType Directory -Path $src | Out-Null
    Invoke-Checked git archive --format=zip "--output=$out\source.zip" $sha
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory("$out\source.zip", $src, [Text.Encoding]::UTF8)

    $tools = Join-Path $PWD 'ThirdParty\ReportTools'
    $manifest = Get-Content "$tools\manifest.json" -Raw | ConvertFrom-Json
    $dest = "$app\Tools\Pandoc"
    New-Item -ItemType Directory -Path $dest | Out-Null
    foreach ($entry in $manifest.files.PSObject.Properties) {
        if ($entry.Name -match '(^[\\/]|:|\.\.)') { throw "Invalid path: $($entry.Name)" }
        $file = Join-Path $dest $entry.Name
        New-Item -ItemType Directory -Force -Path (Split-Path $file) | Out-Null
        Copy-Item -LiteralPath (Join-Path $tools $entry.Name) -Destination $file
        if ((Get-FileHash $file -Algorithm SHA256).Hash -ne $entry.Value) {
            throw "Hash mismatch: $file"
        }
    }
    Copy-Item "$tools\manifest.json" $dest
    $options = @('-c','Release','-r','win-x64','--self-contained','true',
        "-p:Version=$Version","-p:SourceRevisionId=$sha",'-p:BundleCli=false',
        '-p:DebugType=None','-p:DebugSymbols=false','-v:q')
    Invoke-Checked dotnet publish "$src\OpenCS\OpenCS.csproj" @options -o $app
    Invoke-Checked dotnet publish "$src\OpenCS.Cli\OpenCS.Cli.csproj" @options -o "$app\cli"
    foreach ($exe in @("OpenCS.exe","cli\OpenCS.Cli.exe")) {
        $actual = (Get-Item "$app\$exe").VersionInfo.ProductVersion
        if ($actual -ne "$Version+$sha") { throw "$exe version: $actual" }
    }
    foreach ($name in @('coreclr.dll','cli\coreclr.dll','Tools\Pandoc\pandoc.exe','Tools\Pandoc\typst.exe',
                         'DataSource\Sortamenty.db3','cli\DataSource\Sortamenty.db3','Images\OpenCSDoc.ico')) {
        if (!(Test-Path "$app\$name")) { throw "Missing $name" }
    }
    Invoke-Checked "$app\cli\OpenCS.Cli.exe" --help | Out-Null
    Invoke-Checked $Iscc /Q "/DAppVersion=$Version" "/DReleaseDir=$out" "$src\tools\OpenCS.iss"
    $name = "OpenCS-$Version-win-x64-Setup.exe"
    $setup = "$out\$name"
    $hash = (Get-FileHash $setup -Algorithm SHA256).Hash
    "$hash  $name" | Set-Content "$setup.sha256" -Encoding ASCII
    Write-Output "$setup ($hash)"
    if ($UploadDraft) {
        Invoke-Checked gh release create $tag $setup "$setup.sha256" --repo $repo --verify-tag --draft --title "OpenCS $Version" --generate-notes
    }
} finally {
    Pop-Location
}
