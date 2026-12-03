param(
    [Parameter(Mandatory)][string]$Sdk,
    [string]$ControllerIp,
    [Parameter(Mandatory)][ValidateSet('inspect', 'read', 'load', 'step', 'run', 'pause', 'stop')][string]$Action,
    [string]$Project,
    [string]$Program,
    [int]$Line = -1,
    [int]$DiIndex = 0
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

function Read-CurrentProgram {
    $arguments = [object[]]@([Activator]::CreateInstance($programInfo))
    if ($readName.Invoke($client, $arguments) -ne $true -or $null -eq $arguments[0]) {
        throw '控制器未返回当前工程和程序名。'
    }
    $sample = @{
        project = [string]$arguments[0].prjname
        program = [string]$arguments[0].programname
        run_status = [int]$client.E_GetCurProgramRunStatus()
    }
    if ($programInfo.GetMember('exeprogramName').Length -gt 0) {
        $sample.executing_program = [string]$arguments[0].exeprogramName
    }
    if ($methods.E_GetCurrPC) { $sample.line = [int]$client.E_GetCurrPC() }
    if ($methods.E_GetErrorId) { $sample.alarm_code = [int]$client.E_GetErrorId() }
    if ($methods.E_GetCurRunMode) { $sample.run_mode = [int]$client.E_GetCurRunMode() }
    if ($IncludePosition -and $methods.E_GetCurWPos) {
        try {
            $position = $client.E_GetCurWPos()
            if ([int]$position.getPosType() -eq 1) {
                $xyz = @([double]$position.getX(), [double]$position.getY(), [double]$position.getZ())
                if (@($xyz | Where-Object { [double]::IsNaN($_) -or [double]::IsInfinity($_) }).Count -eq 0) {
                    $sample.world_tcp_xyz = $xyz
                }
            }
        } catch {}
    }
    if ($Action -eq 'read' -and $DiIndex -gt 0 -and $Line -eq $sample.line -and
        $Project -ceq $sample.project -and $Program -ceq $sample.program -and $readDi) {
        try {
            $argsDi = [object[]]@($DiIndex, [Enum]::ToObject($ioType, 0), 1, $null)
            $argsDi[3] = [double[]]@(0.0)
            if ($readDi.Invoke($client, $argsDi) -eq $true -and $argsDi[3].Length -eq 1 -and
                $argsDi[3][0] -in @(0, 1) -and [int]$client.E_GetCurrPC() -eq $Line) {
                $sample.di_index = $DiIndex
                $sample.di_value = [int]$argsDi[3][0]
            }
        } catch {}
    }
    $sample
}

$client = $null
$connected = $false
$mutationRequested = $false
$IncludePosition = $false
try {
    $parsed = $null
    if ($Action -ne 'inspect' -and (-not [System.Net.IPAddress]::TryParse($ControllerIp, [ref]$parsed) -or
        $parsed.AddressFamily -ne [System.Net.Sockets.AddressFamily]::InterNetwork -or
        $parsed.ToString() -cne $ControllerIp)) {
        throw '请输入控制器 IPv4 地址。'
    }
    if ($Action -eq 'load' -and (!$Project.Trim() -or !$Program.Trim())) {
        throw '请输入柜内已有的工程名和程序名。'
    }
    $sdkFile = Get-Item -LiteralPath $Sdk
    $architecture = if ([Environment]::Is64BitProcess) { 'x64' } else { 'x32' }
    if ($sdkFile.Name -ne "EstunApiFroPublic-vc140-$architecture.dll") {
        throw '选中的 DLL 与埃斯顿 SDK 名称或运行进程位数不匹配。'
    }
    $env:PATH = $sdkFile.DirectoryName + ';' + $env:PATH
    [Environment]::CurrentDirectory = $sdkFile.DirectoryName
    $assembly = [Reflection.Assembly]::LoadFrom($sdkFile.FullName)
    $types = @($assembly.GetExportedTypes() | Where-Object Name -CEQ 'EstunApi_CLI')
    if ($types.Count -ne 1) { throw '该 SDK 未公开手册中的 EstunApi_CLI 类型。' }
    $apiType = $types[0]
    $readName = $apiType.GetMethod('E_GetCurProgramName')
    if (!$readName -or $readName.ReturnType -ne [bool]) {
        throw '该 SDK 的程序名读取签名与手册不同。'
    }
    $parameters = $readName.GetParameters()
    if ($parameters.Length -ne 1 -or !$parameters[0].ParameterType.IsByRef) {
        throw '该 SDK 的程序名参数与手册不同。'
    }
    $programInfo = $parameters[0].ParameterType.GetElementType()
    foreach ($name in 'prjname', 'programname') {
        if ($programInfo.GetMember($name).Length -eq 0) {
            throw "该 SDK 的程序信息缺少字段 ${name}。"
        }
    }
    $connect = $apiType.GetMethod('connectToServer', [type[]]@([string], [bool]))
    $load = $apiType.GetMethod('E_LoadProgame', [type[]]@([string], [string]))
    $runStatus = $apiType.GetMethod('E_GetCurProgramRunStatus', [type[]]@())
    if (!$connect -or $connect.ReturnType -ne [bool] -or !$load -or $load.ReturnType -ne [bool] -or
        !$runStatus -or (!$runStatus.ReturnType.IsEnum -and $runStatus.ReturnType -ne [int])) {
        throw '该 SDK 缺少兼容的连接、加载或运行状态接口。'
    }
    $methods = @{}
    foreach ($name in @('E_GetCurrPC','E_GetErrorId','E_GetCurRunMode','E_GetSysMode','E_GetEmergencyBtnStatus',
        'E_GetServoOn','E_ProgRun','E_ProgPause','E_ProgStop','E_GetCurWPos')) {
        $methods[$name] = $apiType.GetMethod($name, [type[]]@())
    }
    $runMethods = @('E_GetCurrPC','E_GetErrorId','E_GetCurRunMode','E_GetSysMode','E_GetEmergencyBtnStatus',
        'E_GetServoOn','E_ProgRun')
    $canRun = @($runMethods | Where-Object { !$methods[$_] }).Count -eq 0
    $modeType = if ($methods.E_GetCurRunMode) { $methods.E_GetCurRunMode.ReturnType }
    $setRunMode = $null
    if ($modeType -and $modeType.IsEnum -and
        [Enum]::GetName($modeType, 1) -eq 'step' -and [Enum]::GetName($modeType, 2) -eq 'sustain') {
        $setRunMode = $apiType.GetMethod('E_SetRunMode', [type[]]@($modeType))
        if ($setRunMode -and $setRunMode.ReturnType -ne [bool]) { $setRunMode = $null }
    }
    $canPause = $null -ne $methods.E_ProgPause
    $canStop = $null -ne $methods.E_ProgStop
    $readDi = $null
    $ioType = $null
    foreach ($method in $apiType.GetMethods()) {
        if ($method.Name -ne 'E_GetIOValue' -or $method.ReturnType -ne [bool]) { continue }
        $p = $method.GetParameters()
        if ($p.Length -eq 4 -and $p[0].ParameterType -eq [int] -and $p[1].ParameterType.IsEnum -and
            [Enum]::GetName($p[1].ParameterType, 0) -in @('DI', 'DIGITAL_INPUT') -and
            $p[2].ParameterType -eq [int] -and $p[3].ParameterType -in @([double[]], [double[]].MakeByRefType())) {
            $readDi = $method
            $ioType = $p[1].ParameterType
            break
        }
    }
    if ($Action -eq 'inspect') {
        [Console]::WriteLine((@{sdk_verified = $true; architecture = $architecture; can_run = $canRun;
            can_pause = $canPause; can_stop = $canStop; can_change_run_mode = [bool]$setRunMode;
            can_read_di = [bool]$readDi} | ConvertTo-Json -Compress))
        return
    }
    $client = [Activator]::CreateInstance($apiType)
    $connected = $client.connectToServer($ControllerIp, $false) -eq $true
    if (!$connected) { throw '连接埃斯顿 APIServer 失败，请核对控制器地址和 API 服务状态。' }
    $IncludePosition = $Action -eq 'read'
    $current = Read-CurrentProgram
    if ($Action -eq 'load') {
        if ($current.run_status -ne 3) { throw '控制器程序须处于停止状态才能加载。' }
        $mutationRequested = $true
        if ($client.E_LoadProgame($Project, $Program) -ne $true) {
            throw '控制器拒绝加载，请核对工程及程序名是否已存在。'
        }
        $current = Read-CurrentProgram
        if ($current.run_status -ne 3 -or $current.project -cne $Project -or $current.program -cne $Program) {
            throw '控制器读回的工程、程序或运行状态与加载目标不一致。'
        }
        $current.loaded_verified = $true
    } elseif ($Action -in @('step', 'run')) {
        if (!$canRun) { throw 'SDK 缺少执行前核对所需的接口。' }
        if ($Line -lt 0 -or $Line -ne $current.line -or $Project -cne $current.project -or
            $Program -cne $current.program -or
            ($current.executing_program -and $current.executing_program -cne $Program)) {
            throw '当前工程、程序或执行行已变化，请重新读取。'
        }
        $expectedMode = if ($Action -eq 'step') { 1 } else { 2 }
        if ($current.run_status -notin @(2, 3) -or $current.alarm_code -ne 0 -or
            [int]$client.E_GetSysMode() -notin @(2, 5) -or
            $client.E_GetEmergencyBtnStatus() -ne $false -or [int]$client.E_GetServoOn() -ne 1) {
            throw '执行需要控制器处于远程或 API 模式、伺服已使能、急停未触发且无报警。'
        }
        if ($current.run_mode -ne $expectedMode) {
            if (!$setRunMode -or $current.run_mode -notin @(1, 2)) {
                throw '当前 SDK 无法确认并切换单步或连续模式。'
            }
            $mutationRequested = $true
            if ($setRunMode.Invoke($client, [object[]]@([Enum]::ToObject($modeType, $expectedMode))) -ne $true) {
                throw '控制器拒绝切换执行模式。'
            }
            $current = Read-CurrentProgram
            if ($current.run_mode -ne $expectedMode -or $current.run_status -notin @(2, 3) -or
                $current.alarm_code -ne 0 -or $current.line -ne $Line -or $current.project -cne $Project -or
                $current.program -cne $Program) {
                throw '模式切换后的执行状态核对失败，未发送运行指令。'
            }
        }
        $mutationRequested = $true
        if ($client.E_ProgRun() -ne $true) { throw '控制器拒绝执行请求。' }
        $IncludePosition = $true
        $current = Read-CurrentProgram
        $current.command_acknowledged = $true
    } elseif ($Action -in @('pause', 'stop')) {
        if ($Action -eq 'pause' -and !$canPause -or $Action -eq 'stop' -and !$canStop) {
            throw '该 SDK 未提供请求的程序控制接口。'
        }
        $before = $current
        $mutationRequested = $true
        $ok = if ($Action -eq 'pause') { $client.E_ProgPause() } else { $client.E_ProgStop() }
        if ($ok -ne $true) { throw '控制器拒绝程序控制请求。' }
        $IncludePosition = $true
        $current = Read-CurrentProgram
        if ($before.ContainsKey('line')) { $current.line_before_command = $before.line }
        $current.command_acknowledged = $true
    }
    [Console]::WriteLine(($current | ConvertTo-Json -Compress))
} catch {
    $problem = $_.Exception.GetBaseException().Message
    if ($mutationRequested) { $problem = '请求已发出，请重新读取控制器核对实际状态。' + $problem }
    [Console]::WriteLine((@{type = 'error'; message = $problem} | ConvertTo-Json -Compress))
    exit 1
} finally {
    if ($connected) { try { $null = $client.disConnect() } catch {} }
    if ($client -is [IDisposable]) { try { $client.Dispose() } catch {} }
}
