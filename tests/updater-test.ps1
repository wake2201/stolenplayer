# 0.1.4: the built updater inside the real BepInEx 5.4.23.5 preloader code (its own patcher discovery and initializer call), on a
# temporary game folder filled from the test package. No Unity, no game start, no network.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot; $script:pass = 0; $script:fail = 0
function Check($n, $ok) { if ($ok) { $script:pass++; Write-Host "PASS  $n" } else { $script:fail++; Write-Host "FAIL  $n" } }
function Sha($f) { (Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash.ToLowerInvariant() }
$ver = [regex]::Match((Get-Content "$repo\src\Shared\ReleaseVersion.cs" -Raw), 'Public = "([^"]+)"').Groups[1].Value
$pkg = "$repo\build\test-release\StolenPlayer-v$ver"; if (-not (Test-Path $pkg)) { Write-Host 'Test package missing; run tools\build.ps1 -Package first.'; exit 2 }
$g = Join-Path ([IO.Path]::GetTempPath()) ('ts2mp-updater-' + [Guid]::NewGuid().ToString('N')); $mod = "$g\BepInEx\plugins\TS2MP"
New-Item -ItemType Directory -Force "$g\Thief Simulator 2_Data\Managed", "$g\BepInEx\config" | Out-Null
Copy-Item "$pkg\*" $g -Recurse -Force; Copy-Item "$pkg\.doorstop_version" $g -Force
'exe' | Set-Content "$g\Thief Simulator 2.exe"; 'game' | Set-Content "$g\Thief Simulator 2_Data\Managed\Assembly-CSharp.dll"; 'user' | Set-Content "$g\BepInEx\config\user.cfg"
# staged "next" version: other plugin bytes, one new file, one removed
$st = "$g\BepInEx\TS2MP-update\staged"; New-Item -ItemType Directory -Force "$st\BepInEx\plugins" | Out-Null
Copy-Item $mod "$st\BepInEx\plugins\TS2MP" -Recurse; Copy-Item "$g\*.txt" $st
[IO.File]::WriteAllText("$st\BepInEx\plugins\TS2MP\TS2MP.Plugin.dll", 'next plugin'); [IO.File]::WriteAllText("$st\BepInEx\plugins\TS2MP\Next.txt", 'new'); Remove-Item "$st\BepInEx\plugins\TS2MP\THIRD-PARTY-NOTICES.txt"
$lines = @(); foreach ($l in Get-Content "$mod\manifest.sha256") { if ($l -match '^[0-9a-f]{64}  (.+)$' -and $Matches[1] -notmatch 'THIRD-PARTY') { $r = $Matches[1]; if ($r -like 'BepInEx/plugins/*') { $lines += (Sha "$st\$r") + '  ' + $r } else { $lines += $l } } }
$lines += (Sha "$st\BepInEx\plugins\TS2MP\Next.txt") + '  BepInEx/plugins/TS2MP/Next.txt'
[IO.File]::WriteAllText("$st\BepInEx\plugins\TS2MP\manifest.sha256", ("# StolenPlayer version=9.9.9 protocol=99 bepinex=5.4.23.5 game=1.27c files=$($lines.Count)`n" + ($lines -join "`n") + "`n"))

$child = @"
`$ErrorActionPreference='Stop'; `$g='$g'; `$c="`$g\BepInEx\core"
foreach (`$d in 'Mono.Cecil','0Harmony','MonoMod.Utils','MonoMod.RuntimeDetour','BepInEx','BepInEx.Preloader') { [void][Reflection.Assembly]::LoadFrom("`$c\`$d.dll") }
`$bf=[Reflection.BindingFlags]'Static,Public,NonPublic'
`$set=[BepInEx.Paths].GetMethod('SetExecutablePath',`$bf); `$a=New-Object object[] `$set.GetParameters().Count; `$a[0]="`$g\Thief Simulator 2.exe"; [void]`$set.Invoke(`$null,`$a)
trap { `$e=`$_.Exception; while (`$e) { "error " + `$e.GetType().Name + ' ' + `$e.Message; `$e=`$e.InnerException }; exit 1 }
`$p=[BepInEx.Preloader.Patching.AssemblyPatcher]
`$p.GetMethod('AddPatchersFromDirectory',`$bf).Invoke(`$null,@("`$g\BepInEx\patchers"))
"patchers " + `$p.GetProperty('PatcherPlugins',`$bf).GetValue(`$null,`$null).Count
if ('MODE' -eq 'approve') { `$a=[AppDomain]::CurrentDomain.GetAssemblies() | ? { `$_.GetName().Name -eq 'TS2MP.Updater' }; `$t=`$a.GetType('TS2MP.Shared.UpdateInstall'); [Activator]::CreateInstance(`$t,@(`$g,`$null)).Approve('9.9.9','$ver') }
`$p.GetMethod('InitializePatchers',`$bf).Invoke(`$null,@())
"outcome " + [AppDomain]::CurrentDomain.GetData('TS2MP.Updater')
"@
function Start-Preloader($mode) { $f = "$g\child-$mode.ps1"; $child.Replace('MODE', $mode) | Set-Content $f -Encoding UTF8; $o = & powershell -NoProfile -ExecutionPolicy Bypass -File $f; Remove-Item $f; $o | ForEach-Object { Write-Host "      $_" }; ($o -join '|') }

$fixed = @{}; foreach ($f in Get-ChildItem $g -Recurse -File -Force) { $r = $f.FullName.Substring($g.Length + 1); if ($r -notlike 'BepInEx\TS2MP-update*') { $fixed[$r] = Sha $f.FullName } }
$o = Start-Preloader 'approve'
Check 'BepInEx finds exactly one patcher in the package and runs it' ($o -match 'patchers 1')
Check 'approved update installed by the preloader step' ($o -match 'outcome Installed' -and (Get-Content "$mod\TS2MP.Plugin.dll" -Raw) -eq 'next plugin' -and (Test-Path "$mod\Next.txt") -and -not (Test-Path "$mod\THIRD-PARTY-NOTICES.txt"))
$bad = @($fixed.Keys | Where-Object { $_ -notlike 'BepInEx\plugins\TS2MP\*' -and (Sha "$g\$_") -ne $fixed[$_] })
Check 'loader, core, updater, config and game files byte-identical' ($bad.Count -eq 0)
$o = Start-Preloader 'start'
$bad = @($fixed.Keys | Where-Object { -not (Test-Path -LiteralPath "$g\$_") -or (Sha "$g\$_") -ne $fixed[$_] })
Check 'next start without a confirmation of the new plugin: previous version restored completely' ($o -match 'outcome RolledBack' -and $bad.Count -eq 0 -and -not (Test-Path "$mod\Next.txt"))
$o = Start-Preloader 'start'
Check 'normal start: nothing to do' ($o -match 'outcome Nothing')
Remove-Item $g -Recurse -Force
Write-Host "RESULT: $script:pass passed, $script:fail failed"; if ($script:fail) { exit 1 } else { exit 0 }
