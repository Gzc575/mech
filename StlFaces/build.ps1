Push-Location $PSScriptRoot
try {
    $fx="$env:windir\Microsoft.NET\Framework64\v4.0.30319"
    & "$fx\csc.exe" /nologo /codepage:65001 /target:winexe /platform:x64 /define:STANDALONE /r:System.Web.Extensions.dll /r:$fx\WPF\WindowsBase.dll /r:$fx\WPF\PresentationCore.dll /r:$fx\WPF\PresentationFramework.dll /r:System.Xaml.dll /resource:worker.py /resource:stl_face_thickness.py /resource:face_source.py /resource:ui.xaml /out:GZC-STL.exe Thickness.cs
    if ($LASTEXITCODE -ne 0) { throw 'STL build failed' }
} finally { Pop-Location }
