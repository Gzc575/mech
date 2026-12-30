param([string]$Exe="$PSScriptRoot\..\MECH-GZC.exe")
$ErrorActionPreference='Stop'
$t=[Reflection.Assembly]::LoadFile((Resolve-Path $Exe).Path).GetType('MechMindExportTool.Tool')
$resolve=$t.GetMethod('ResolveControl',[Reflection.BindingFlags]'NonPublic,Static')
$details=$t.GetMethod('ControlDetails',[Reflection.BindingFlags]'NonPublic,Static')
$root=Join-Path ([IO.Path]::GetTempPath()) ('GzcControlTest-'+[guid]::NewGuid().ToString('N'))
function Test-ControlChoice([string]$manual,[string[]]$running,[string]$expect){
 $parameters=[object[]]@($manual,$running,[string[]]@($root),'')
 $actual=$resolve.Invoke($null,$parameters)
 if($actual -ne $expect){throw "Expected $expect, got $actual"}
}
try{
 $dir=Join-Path $root 'mech-station'
 $file=Join-Path $dir 'mmind_station.exe'
 $robot=Join-Path $root 'StationRobot_native\StationRobotHost.exe'
 $deploy=Join-Path $dir 'data\station-cell\deployments\test'
 [void][IO.Directory]::CreateDirectory($deploy)
 Test-ControlChoice '' @() ''
 [IO.File]::WriteAllText($file,'')
 Test-ControlChoice '' @() $file
 [void][IO.Directory]::CreateDirectory((Join-Path $root 'StationRobot_native\config'))
 [IO.File]::WriteAllText($robot,'')
 Test-ControlChoice '' @() ''
 Test-ControlChoice '' @($robot) $robot
 Test-ControlChoice '' @($file,$robot) $file
 Test-ControlChoice '' @($file,$file) ''
 Test-ControlChoice 'manual.exe' @($file) 'manual.exe'
 [IO.File]::WriteAllText("$dir\data\active-solution.json",'{"skeletonName":"station-cell"}')
 [IO.File]::WriteAllText("$dir\data\station-cell\active-deployment.json",'{"deploymentId":"test"}')
 [IO.File]::WriteAllText("$deploy\deployment.json",'{"id":"test","name":"sample-A"}')
 [IO.File]::WriteAllText("$dir\station.ini","[programPaths]"+[Environment]::NewLine+"stationRobot=missing.exe")
 $text=$details.Invoke($null,@([string]$file))
 if($text -notmatch 'station-cell.*sample-A' -or $text -notmatch 'missing.exe'){throw $text}
 [IO.File]::WriteAllText("$deploy\deployment.json",'{"id":"other","name":"sample-B"}')
 if($details.Invoke($null,@([string]$file)) -match 'sample-B'){throw 'mismatched deployment'}
 [IO.File]::WriteAllText("$root\StationRobot_native\config\plc_io_config.json",'{"ip":"192.0.2.1","plc_type":"auto"}')
 if($details.Invoke($null,@([string]$robot)) -notmatch '192.0.2.1.*auto'){throw 'plc config'}
 [IO.File]::WriteAllText("$dir\data\active-solution.json",'{"skeletonName":".."}')
 try{$details.Invoke($null,@([string]$file));throw 'accepted traversal'}catch {if($_.Exception.GetBaseException() -isnot [IO.InvalidDataException]){throw}}
 [IO.File]::WriteAllText("$dir\station.ini","[programPaths]"+[Environment]::NewLine+"stationRobot=..\StationRobot_native\StationRobotHost.exe")
 [IO.File]::WriteAllText("$root\StationRobot_native\config\hub_config.json",'{"hub_address":"127.0.0.1:5308"}')
 [IO.File]::WriteAllText("$root\StationRobot_native\config\plc_io_config.json",'{"ip":"192.0.2.1","plc_type":"auto","service_name":"plc"}')
 $flags=[Reflection.BindingFlags]'NonPublic,Static'
 $hint=$t.GetMethod('ReadStationPlcHint',$flags).Invoke($null,@([string]$file))
 $row=New-Object 'System.Collections.Generic.Dictionary[string,object]'
 $row['ready']=$true
 $row['hub_address']='127.0.0.1:5308'
 $row['ip']='192.0.2.1'
 $row['name']='plc'
 $row['plc_type']='ab'
 if(!$hint.Matches($row)){throw 'failed to match station'}
 $row['ready']=$false
 if($hint.Matches($row)){throw 'accepted stale row'}
 $row['ready']=$true
 $row['ip']='192.0.2.2'
 if($hint.Matches($row)){throw 'accepted other plc'}
 $check=$t.GetMethod('CheckPlcConditions',$flags)
 $bits=[System.Numerics.BigInteger]::Parse('2')
 function Test-Condition([string]$text,[bool]$any,[string]$pattern){
  $msg=$check.Invoke($null,@($text,$bits,8,$any))
  if($msg -notmatch $pattern){throw $msg}
 }
 Test-Condition 'DI1=1,DI0=1' $false 'DI0 当前 0'
 Test-Condition 'DI1=1,DI0=1' $true '指定条件已满足'
 Test-Condition 'DI1=1,DI0=0' $false '指定条件已满足'
 Test-Condition 'DI1=1,DI1=0' $false '冲突'
 Test-Condition 'DI8=0' $false '实际范围'
 $fresh=$t.GetMethod('StationSampleProblem',$flags)
 if(!$fresh.Invoke($null,@($false,$true,[long]0,'plc',8))){throw 'offline'}
 if(!$fresh.Invoke($null,@($true,$true,[long]1501,'plc',8))){throw 'expired'}
 if(!$fresh.Invoke($null,@($true,$true,[long]20,'workstation',8))){throw 'wrong space'}
 if($fresh.Invoke($null,@($true,$true,[long]20,'plc',8))){throw 'valid'}
 '23 offline checks passed'
}finally{
 if((Split-Path $root -Leaf) -match '^GzcControlTest-[a-f0-9]{32}$' -and (Split-Path $root -Parent) -eq [IO.Path]::GetTempPath().TrimEnd('\')){
  Remove-Item -LiteralPath $root -Recurse -Force
 }
}
