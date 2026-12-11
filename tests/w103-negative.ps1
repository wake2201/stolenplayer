# W10.3 negative control: builds tests\W103Legacy0372.cs against the 0.37.2 sources of src\Shared (git commit
# bc87cde, read with git archive into a temp folder - the working tree is not touched) and runs it over real LiteNetLib.
# Expected exit code 1 (Player-1-first + reclaim and the incomplete capture reproduced). Usage: powershell -File tests\w103-negative.ps1
param([string]$Commit = 'bc87cde')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tmp  = Join-Path ([IO.Path]::GetTempPath()) ("ts2mp-legacy-" + $Commit + "-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force $tmp | Out-Null
& git -C $repo archive --format=tar -o (Join-Path $tmp 'src.tar') $Commit src/Shared
if ($LASTEXITCODE -ne 0) { throw "git archive failed" }
& tar -xf (Join-Path $tmp 'src.tar') -C $tmp
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$lnl = Join-Path $repo 'lib\LiteNetLib.dll'
$exe = Join-Path $tmp 'W103Legacy0372.exe'
$shared = @(Get-ChildItem (Join-Path $tmp 'src\Shared\*.cs') | ForEach-Object FullName)
& $csc /nologo /optimize+ /target:exe "/out:$exe" "/r:$lnl" @shared (Join-Path $PSScriptRoot 'W103Legacy0372.cs')
if ($LASTEXITCODE -ne 0) { throw "legacy build failed" }
Copy-Item $lnl $tmp -Force
& $exe
$code = $LASTEXITCODE
Write-Host "legacy exit code $code (1 = defect reproduced on $Commit)"
exit $code
