param([string]$Exe="$PSScriptRoot\..\MECH-GZC.exe")
$ErrorActionPreference='Stop'
$a=[Reflection.Assembly]::LoadFile((Resolve-Path $Exe).Path)
$t=$a.GetType('MechMindExportTool.Tool+RunJournal',$true)
$j=[Activator]::CreateInstance($t,[object[]]@(4))
foreach($source in 'Vision','Viz','PLC','机器人'){
 $j.Add($source,'test','DI7','step-12')
}
$rows=$j.Snapshot('全部','')
if($rows.Length -ne 4 -or $rows[0].Sequence -ne 1 -or $rows[3].Sequence -ne 4){throw 'order'}
if($j.Snapshot('PLC','di7').Length -ne 1 -or $j.Snapshot('全部','step-12').Length -ne 4){throw 'filter'}
$j.Add('Viz','error','error','step-13')
if($j.Dropped -ne 1 -or $j.Snapshot('Vision','').Length -ne 0){throw 'capacity'}
if($rows[0].Source -ne 'Vision'){throw 'snapshot changed'}
$f=Join-Path ([IO.Path]::GetTempPath()) ('GzcJournal-'+[guid]::NewGuid().ToString('N')+'.jsonl')
try{
 $t::Export($f,$rows)
 $lines=[IO.File]::ReadAllLines($f)
 if($lines.Length -ne 4 -or ($lines[3]|ConvertFrom-Json).Source -ne '机器人'){throw 'export'}
 try{$t::Export($f,$rows);throw 'overwritten'}catch{if($_.Exception.GetBaseException() -isnot [IO.IOException]){throw}}
}finally{if(Test-Path $f){Remove-Item -LiteralPath $f}}
$j.Clear()
if($j.Snapshot('全部','').Length -ne 0 -or $j.Dropped -ne 0){throw 'clear'}
'Journal checks passed'
