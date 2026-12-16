param(
    [string]$CleanPackage,
    [string]$RuntimeArchive,
    [string]$Python = 'python'
)

if($CleanPackage -and !$RuntimeArchive){
    throw '生成桌面验收包需用 -RuntimeArchive 指定一份含两套运行环境的 GZC 发布包。'
}

$taskApp=$PSScriptRoot
$taskFx=Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$taskRefs=@('System.dll','System.Core.dll','System.Security.dll','System.Web.Extensions.dll','System.Numerics.dll','System.Windows.Forms.dll','System.Drawing.dll','System.Xaml.dll','System.IO.Compression.dll','System.IO.Compression.FileSystem.dll','WPF/PresentationFramework.dll','WPF/PresentationCore.dll','WPF/WindowsBase.dll','WPF/UIAutomationClient.dll','WPF/UIAutomationTypes.dll') | ForEach-Object {'/reference:'+(Join-Path $taskFx $_)}
$taskRefs += @('Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.Wpf.dll') | ForEach-Object {'/reference:'+(Join-Path $taskApp $_)}
$taskRefs += @('System.Runtime.WindowsRuntime.dll','System.Runtime.dll','System.Threading.Tasks.dll','System.ObjectModel.dll') | ForEach-Object {'/reference:'+(Join-Path $taskFx $_)}
$taskRefs += @('Windows.Foundation.winmd','Windows.Graphics.winmd','Windows.Storage.winmd') | ForEach-Object {'/reference:'+(Join-Path "$env:WINDIR/System32/WinMetadata" $_)}
$taskSources=Get-ChildItem -LiteralPath $taskApp -Filter '*.cs' | Where-Object Name -NotIn @('EyeCapture.cs','VizNativeSelection.cs') | ForEach-Object FullName
$taskSources += Join-Path $taskApp 'StlFaces/Thickness.cs'
$taskRefs += "/resource:$taskApp/界面/问题画布.html,ProblemBoard.html"
$taskRefs += 'worker.py','stl_face_thickness.py','face_source.py','ui.xaml' | ForEach-Object {"/resource:$taskApp/StlFaces/$_,$_"}
& "$taskFx/csc.exe" /nologo /target:winexe /platform:x64 /codepage:65001 /main:MechMindExportTool.Tool /optimize+ "/out:$taskApp/MECH-GZC.exe" "/win32icon:$taskApp/app-icon.ico" $taskRefs $taskSources
if($LASTEXITCODE -ne 0){throw 'Build failed'}

if($CleanPackage){
    & $Python (Join-Path $taskApp 'tools/package_clean.py') $CleanPackage --runtime-archive $RuntimeArchive
    if($LASTEXITCODE -ne 0){throw 'Clean packaging failed'}
}
