$ErrorActionPreference="Stop"
$repo=Split-Path -Parent $PSScriptRoot
$dst=Join-Path $repo 'IO总表'
if(!(Test-Path "$dst/runtime/python.exe")){throw '请先把独立版 v1.2 的 runtime 目录解压到仓库根目录的 IO总表 下。'}
Copy-Item "$PSScriptRoot/runtime/*.py" "$dst/runtime" -Force
Copy-Item "$repo/程序/rokae/*" "$dst/runtime/rokae" -Force
Copy-Item "$PSScriptRoot/使用说明.txt" $dst -Force
Copy-Item "$PSScriptRoot/ui.cs" $dst -Force
Push-Location $dst
try {
foreach($f in "NativeTheme","NativePageSettings","NativeGlassMaterial"){
 $s=[IO.File]::ReadAllText("$repo\$f.cs"); $s=$s.Substring(0,$s.IndexOf("public partial class Tool")).Replace('||b.DataContext is IoChannel','')+'}'
 $s|Set-Content "$f.cs"
}
$x=[IO.File]::ReadAllText("$repo\界面\主窗口.xaml")
$x=$x.Substring(0,$x.IndexOf('</Window.Resources>'))+'</Window.Resources></Window>'
$x.Replace(';assembly=MECH-GZC',';assembly=MechGzcIO12')|Set-Content shell.xaml
$fx="$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319"
$refs='System.dll','System.Core.dll','System.Web.Extensions.dll','System.Drawing.dll','System.Windows.Forms.dll','System.Xaml.dll','WPF/PresentationFramework.dll','WPF/PresentationCore.dll','WPF/WindowsBase.dll','WPF/UIAutomationClient.dll','WPF/UIAutomationTypes.dll','System.Runtime.WindowsRuntime.dll','System.Runtime.dll','System.Threading.Tasks.dll','System.ObjectModel.dll'|ForEach-Object {"/r:$fx/$_"}
$refs += @('Windows.Foundation.winmd','Windows.Graphics.winmd','Windows.Storage.winmd') | ForEach-Object {"/r:$env:WINDIR/System32/WinMetadata/$_"}
$src='NativeThemePalette.cs','StationSetupAppearance.cs','GzcDesktopWallpaper.cs','NativeDesktopGlass.cs','GzcShellWallpaperCapture.cs' |ForEach-Object {"$repo\$_"}
& "$fx/csc.exe" /nologo /codepage:65001 /platform:x64 /target:winexe /out:MechGzcIO12.exe /resource:shell.xaml,shell.xaml "/win32icon:$repo/app-icon.ico" $refs $src *.cs
if($LASTEXITCODE){throw 'compile'}
}finally{Pop-Location}
