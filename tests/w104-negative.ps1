# W10.4 negative control: builds tests\W104Legacy0373.cs against the 0.37.3 sources of src\Shared (git commit
# c96025f, read with git archive into a temp folder - the working tree is not touched) and runs it over real LiteNetLib.
# Expected exit code 1 (shared-reader dispatch + duplicate vehicle pursuit reproduced). Usage: powershell -File tests\w104-negative.ps1
param([string]$Commit = 'c96025f')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tmp  = Join-Path ([IO.Path]::GetTempPath()) ("ts2mp-legacy-" + $Commit + "-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force $tmp | Out-Null
& git -C $repo archive --format=tar -o (Join-Path $tmp 'src.tar') $Commit src/Shared
if ($LASTEXITCODE -ne 0) { throw "git archive failed" }
& tar -xf (Join-Path $tmp 'src.tar') -C $tmp
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$lnl = Join-Path $repo 'lib\LiteNetLib.dll'
$exe = Join-Path $tmp 'W104Legacy0373.exe'
$shared = @(Get-ChildItem (Join-Path $tmp 'src\Shared\*.cs') | ForEach-Object FullName)
& $csc /nologo /optimize+ /target:exe "/out:$exe" "/r:$lnl" @shared (Join-Path $PSScriptRoot 'W104Legacy0373.cs')
if ($LASTEXITCODE -ne 0) { throw "legacy build failed" }
Copy-Item $lnl $tmp -Force
& $exe
$code = $LASTEXITCODE
Write-Host "legacy exit code $code (1 = defect reproduced on $Commit)"
exit $code
