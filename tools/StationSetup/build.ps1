$assetRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$root = if ($args.Count) { [IO.Path]::GetFullPath($args[0]) } else { Join-Path $PSScriptRoot 'build' }
New-Item -ItemType Directory -Path $root -Force | Out-Null
Copy-Item -LiteralPath "$assetRoot/app-icon.ico","$assetRoot/Microsoft.Web.WebView2.Core.dll","$assetRoot/Microsoft.Web.WebView2.Wpf.dll","$assetRoot/WebView2Loader.dll","$assetRoot/界面/程序示教/WebView2-License.txt","$PSScriptRoot/README.md" -Destination $root
Copy-Item -LiteralPath "$PSScriptRoot/ui" -Destination $root -Recurse -Force
$fx=Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$refs=@('System.dll','System.Core.dll','System.Xaml.dll','System.Web.Extensions.dll','WPF/PresentationFramework.dll','WPF/PresentationCore.dll','WPF/WindowsBase.dll')|ForEach-Object{ '/r:'+(Join-Path $fx $_) }
$refs+=@('Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.Wpf.dll')|ForEach-Object{ '/r:'+(Join-Path $root $_) }
Push-Location -LiteralPath $root
& "$fx/csc.exe" /nologo /target:winexe /codepage:65001 /platform:x64 "/win32icon:$root/app-icon.ico" "/out:$root/StationSetup.exe" $refs (Join-Path $PSScriptRoot 'StationSetup.cs')
$buildCode=$LASTEXITCODE
Pop-Location
if($buildCode){throw '构建失败'}
$test=Start-Process -FilePath "$root/StationSetup.exe" -WindowStyle Hidden -ArgumentList '--self-test' -Wait -PassThru
if($test.ExitCode){throw '离线自检失败'}
'STATION_SETUP_BUILD_AND_SELF_TEST_PASS'
