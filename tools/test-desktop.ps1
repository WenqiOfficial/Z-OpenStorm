[CmdletBinding(DefaultParameterSetName='Demo')]
param(
    [Parameter(Mandatory)][string]$AppPath,
    [Parameter(ParameterSetName='Demo')][string]$DemoEvidenceDirectory,
    [Parameter(Mandatory, ParameterSetName='Hardware')][switch]$VerifyHardwareLogo,
    [Parameter(Mandatory, ParameterSetName='Hardware')][string]$DiagnosticsPath,
    [Parameter(Mandatory, ParameterSetName='Hardware')][string]$EvidenceDirectory
)

$ErrorActionPreference = 'Stop'
if ($VerifyHardwareLogo -and $PSVersionTable.PSVersion.Major -lt 7) {
    throw '实卡记录核对需要 PowerShell 7。'
}
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$element = [System.Windows.Automation.AutomationElement]
$scope = [System.Windows.Automation.TreeScope]::Descendants

function Find-Control($property, [string]$value) {
    $condition = [System.Windows.Automation.PropertyCondition]::new($property, $value)
    $window.FindFirst($scope, $condition)
}
function By-Id([string]$value) { Find-Control $element::AutomationIdProperty $value }
function By-Name([string]$value) { Find-Control $element::NameProperty $value }
function Within($container, [string]$name) {
    $condition = [System.Windows.Automation.PropertyCondition]::new($element::NameProperty, $name)
    $container.FindFirst($scope, $condition)
}
function Wait-Until([string]$step, [scriptblock]$condition) {
    $deadline = [DateTime]::UtcNow.AddSeconds(12)
    do {
        if ($child.HasExited) { throw "应用提前退出，退出码 $($child.ExitCode)" }
        if (& $condition) { Write-Output "PASS  $step"; return }
        Start-Sleep -Milliseconds 120
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "未完成 $step"
}
function Click-Control($control) {
    if (!$control) { throw '找不到要操作的控件。' }
    $invoke = $null
    if ($control.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$invoke)) {
        $invoke.Invoke()
    } else {
        $control.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    }
}
function Expand-Control($control) {
    $expand = $null
    if ($control.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$expand)) { $expand.Expand() }
    else { Click-Control $control }
}
function Set-Text($control, [string]$value) {
    $control.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($value)
}
function Toggle-Control($control) { $control.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle() }
function Open-Page([string]$id, [string]$title) {
    Click-Control (By-Id $id)
    Wait-Until "打开$title" { (By-Id 'TitleText').Current.Name -eq $title }
}
function Save-CurrentProfile([string]$name) {
    Click-Control (By-Id 'SaveProfileButton')
    Wait-Until '打开设备方案命名' { $null -ne (By-Name '名称') }
    Set-Text (By-Name '名称') $name
    Click-Control (By-Name '保存')
    Wait-Until "保存设备方案 $name" {
        (By-Id 'Status').Current.Name -eq "已保存「$name」 · 未切换方案" -and (By-Id 'SaveProfileButton').Current.IsEnabled
    }
}
function Value-Of($control) { $control.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value }
function Read-Card([string]$stage) {
    $file = Join-Path $EvidenceDirectory "$stage.json"
    & $DiagnosticsPath --output $file
    if ($LASTEXITCODE -ne 0) { throw "采集 $stage 诊断失败，详情见 $file。" }
    $report = Get-Content -Raw -LiteralPath $file -Encoding utf8 | ConvertFrom-Json
    $cards = @($report.devices | Where-Object { $_.Device.HasLighting -and !$_.Device.Demo })
    if ($cards.Count -ne 1 -or $cards[0].Records.Count -ne 6) { throw '需要一张身份匹配且六区可读的基准卡。' }
    return $cards[0]
}
function Verify-Records($expected, $actual, [int]$logoBrightness = -1) {
    if ($expected.Device.Key -ne $actual.Device.Key) { throw '显卡身份发生变化。' }
    for ($i = 0; $i -lt 6; $i++) {
        $a = [Convert]::FromHexString($expected.Records[$i].Raw)
        $b = [Convert]::FromHexString($actual.Records[$i].Raw)
        if ($a[4] -eq 1 -and $a[5] -eq 0 -and $logoBrightness -ge 0) { $a[11] = [byte]$logoBrightness }
        for ($j = 0; $j -lt 32; $j++) {
            if ($a[$j] -ne $b[$j]) { throw "第 $i 条记录的字节 $j 核对失败。" }
        }
    }
}

$start = @{ FilePath = (Resolve-Path -LiteralPath $AppPath).Path; WindowStyle = 'Hidden'; PassThru = $true }
if ($VerifyHardwareLogo) {
    if (Get-Process -Name FireStorm,ZOpenStorm.App -ErrorAction SilentlyContinue) { throw '请先关闭正在使用的灯控窗口。' }
    $null = New-Item -Path $EvidenceDirectory -ItemType Directory -Force
    $before = Read-Card 'before'
    if (@($before.Records | Where-Object { [Convert]::FromHexString($_.Raw)[2] -ne 1 }).Count) {
        throw '此检查仅适用于已在输出负载组的设备，未修改灯光。'
    }
    $logo = [Convert]::FromHexString($before.Records[3].Raw)
    if ($logo[0] -ne 1 -or $logo[4] -ne 1 -or $logo[5] -ne 0 -or $logo[6] -notin @(0,5,11) -or $logo[11] -notin (2..100)) {
        throw '当前灯光设置不适合只调整一个亮度刻度。'
    }
} else {
    $start.ArgumentList = '--demo'
    $previousDemoRoot = $env:ZOPENSTORM_DEMO_DATA
    if (!$DemoEvidenceDirectory) {
        $DemoEvidenceDirectory = Join-Path ([IO.Path]::GetTempPath()) ('ZOpenStorm/Desktop-' + [guid]::NewGuid().ToString('N'))
    }
    $null = New-Item -ItemType Directory -Path $DemoEvidenceDirectory -Force
    $env:ZOPENSTORM_DEMO_DATA = (Resolve-Path -LiteralPath $DemoEvidenceDirectory).Path
}
$child = $null
$program = $null
try {
    $child = Start-Process @start
    Wait-Until 'WinUI 窗口启动' { $child.Refresh(); $child.MainWindowHandle -ne 0 }
    $window = $element::FromHandle($child.MainWindowHandle)
    if ($VerifyHardwareLogo) {
        Open-Page 'LightingNav' '灯光'
        Wait-Until '实卡窗口已读取负载组 Logo' {
            (By-Id 'ZoneTitle').Current.Name -match '^负载\s*/\s*Logo$' -and
            (By-Id 'BrightnessValue').Current.Name -eq "$($logo[11])%"
        }
        if ((By-Id 'UndoButton').Current.IsEnabled) { throw '设备已有撤销记录，本次测试保留它。' }
        $changedBrightness = [int]$logo[11] - 1
        (By-Id 'Brightness').GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern).SetValue($changedBrightness)
        Wait-Until '单灯区亮度草稿' { (By-Id 'ApplyButton').Current.IsEnabled }
        $attempted = $true
        try {
            Click-Control (By-Id 'ApplyButton')
            Wait-Until '实卡灯区应用成功' { (By-Id 'Status').Current.Name -eq '已回读确认 · 负载 · Logo' }
            Verify-Records $before (Read-Card 'applied') $changedBrightness
            Write-Output 'PASS  独立进程核对六条记录，只有预期亮度发生变化'
        } finally {
            if ($attempted) {
                Wait-Until '实卡可以撤销' { (By-Id 'UndoButton').Current.IsEnabled }
                Click-Control (By-Id 'UndoButton')
                Wait-Until '实卡已撤销' { (By-Id 'Status').Current.Name -eq '已撤销上次灯光写入' }
                Verify-Records $before (Read-Card 'restored')
                Write-Output 'PASS  六条实卡记录均恢复'
            }
        }
        Open-Page 'PerformanceNav' '性能'
        Wait-Until '实卡窗口温度和两路转速' {
            $names = $window.FindAll($scope, [System.Windows.Automation.Condition]::TrueCondition) |
                ForEach-Object { $_.Current.Name }
            (By-Id 'Temperature').Current.Name -match '\d+ °C' -and
                ($names -match '^通道 1 每分钟 \d+ 转$').Count -gt 0 -and
                ($names -match '^通道 2 每分钟 \d+ 转$').Count -gt 0
        }
        return
    }
    Wait-Until '主页载入四个模块和有效 GPU 占用率' {
        (By-Id 'TitleText').Current.Name -eq '主页' -and (By-Id 'HomeLoad').Current.Name -match '\d+%' -and
        (By-Id 'HomeGpu') -and (By-Id 'HomeZone') -and (By-Name '通道 2   0 RPM  ·  0%')
    }
    $navigation = By-Id 'TogglePaneButton'
    $paneName = $navigation.Current.Name
    Click-Control $navigation
    Wait-Until '侧栏可收起' { (By-Id 'TogglePaneButton').Current.Name -ne $paneName }
    Click-Control (By-Id 'TogglePaneButton')
    Wait-Until '侧栏可展开且设置位于底部' { (By-Id 'TogglePaneButton').Current.Name -eq $paneName -and (By-Id 'SettingsItem') }
    Click-Control (By-Id 'EditLayoutButton')
    Wait-Until '主页模块编辑器' { $null -ne (By-Name '已显示模块') }
    Click-Control (Within (By-Name '已显示模块') '风扇转速')
    Click-Control (By-Name '移除')
    Wait-Until '移除模块' { !(Within (By-Name '已显示模块') '风扇转速') }
    Click-Control (By-Name '添加')
    Wait-Until '恢复模块' { $null -ne (Within (By-Name '已显示模块') '风扇转速') }
    Click-Control (Within (By-Name '已显示模块') '风扇转速')
    Click-Control (By-Name '上移')
    Click-Control (By-Name '完成')
    $layoutPath = Join-Path $env:ZOPENSTORM_DEMO_DATA 'interface.json'
    Wait-Until '布局顺序已持久化' {
        (Test-Path -LiteralPath $layoutPath) -and
        (((Get-Content -Raw -Encoding utf8 -LiteralPath $layoutPath | ConvertFrom-Json).Modules -join ',') -eq 'GPU 占用率,显卡详情,风扇转速,灯效调整')
    }
    (By-Id 'HomeBrightness').GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern).SetValue(76)
    Open-Page 'LightingNav' '灯光'
    Wait-Until '主页草稿同步到同一个 Logo 编辑器' {
        (Value-Of (By-Id 'HexBox')) -eq '#FF0000' -and (By-Id 'BrightnessValue').Current.Name -eq '76%'
    }
    Set-Text (By-Id 'HexBox') '#FFE4BD'
    Wait-Until '编辑草稿' { (By-Id 'ApplyButton').Current.IsEnabled }
    Click-Control (By-Id 'ApplyButton')
    Wait-Until '应用并核对回读' { (By-Id 'Status').Current.Name -eq '已回读确认 · 负载 · Logo' }
    Click-Control (By-Id 'RingButton')
    Wait-Until '选择顶部风扇圈' { (By-Id 'ZoneTitle').Current.Name -match '^负载\s*/\s*顶部风扇圈$' }
    Click-Control (By-Id 'LogoButton')
    Wait-Until '切回 Logo 保留已应用的颜色' { (Value-Of (By-Id 'HexBox')) -eq '#FFE4BD' }
    Click-Control (By-Id 'UndoButton')
    Wait-Until '撤销恢复红色' { (Value-Of (By-Id 'HexBox')) -eq '#FF0000' }
    Open-Page 'ProfilesNav' '配置'
    Save-CurrentProfile '默认方案'
    Open-Page 'LightingNav' '灯光'
    Set-Text (By-Id 'HexBox') '#ABCDEF'
    Wait-Until '第二套灯光草稿可应用' { (By-Id 'ApplyButton').Current.IsEnabled }
    Click-Control (By-Id 'ApplyButton')
    Wait-Until '保存方案前提交新配色' { (By-Id 'Status').Current.Name -eq '已回读确认 · 负载 · Logo' }
    Open-Page 'ProfilesNav' '配置'
    Save-CurrentProfile '程序方案'
    Click-Control (Within (By-Id 'ProfileList') '默认方案  ·  默认')
    Click-Control (By-Id 'ApplyProfileButton')
    Wait-Until '手动应用默认方案' { (By-Id 'ProfileState').Current.Name -eq '当前 · 默认方案' -and (By-Id 'ProfileMode').Current.Name -eq '手动控制' }
    Open-Page 'LightingNav' '灯光'
    Wait-Until '手动方案已恢复基准色' { (Value-Of (By-Id 'HexBox')) -eq '#FF0000' }
    Expand-Control (By-Name '预设与输出')
    Wait-Until '输出和预设可操作' { (By-Id 'OutputLoadButton').Current.IsEnabled }
    Click-Control (By-Name '保存此区预设')
    Wait-Until '打开命名预设' { $null -ne (By-Name '名称') }
    (By-Name '名称').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('工作台')
    Click-Control (By-Name '保存')
    Wait-Until '预设已保存' { (By-Id 'Status').Current.Name -eq '预设已保存' }
    Click-Control (By-Id 'OutputLoadButton')
    Wait-Until '手动切换反馈' { (By-Id 'Status').Current.Name -eq '已切换到负载方案' }
    (By-Id 'LoadSwitch').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Wait-Until '负载跟随启动' { (By-Id 'FollowStatus').Current.Name -match '负载输出' }
    (By-Id 'MusicSwitch').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Wait-Until '共享音频包络跟随启动' { (By-Id 'FollowStatus').Current.Name -match '音乐跟随中' -and (By-Id 'TrayButton').Current.IsEnabled }
    Click-Control (By-Id 'TrayButton')
    Wait-Until '收起到系统托盘' { $child.Refresh(); $child.MainWindowHandle -eq 0 }
    $second = Start-Process @start
    if (!$second.WaitForExit(5000)) { throw '演示模式的第二个进程未退出。' }
    Wait-Until '再次启动唤回原窗口' { $child.Refresh(); $child.MainWindowHandle -ne 0 }
    $window = $element::FromHandle($child.MainWindowHandle)
    (By-Id 'MusicSwitch').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    (By-Id 'LoadSwitch').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Wait-Until '停止后台跟随' { !(By-Id 'TrayButton').Current.IsEnabled }
    Open-Page 'PerformanceNav' '性能'
    Wait-Until '温度和独立双通道含有效零值' {
        (By-Id 'Temperature').Current.Name -eq '60 °C' -and (By-Name '通道 1 每分钟 615 转') -and (By-Name '通道 2 每分钟 0 转')
    }
    Wait-Until '回放设备隐藏驱动调速' { !(By-Id 'ApplyFanButton') }
    Wait-Until '性能页显示占用率和显存' {
        (By-Id 'HomeLoad').Current.Name -match '^\d+%' -and
            (By-Id 'MemoryReading').Current.Name -match '^\d+([.,]\d+)? GiB$'
    }
    Open-Page 'SettingsItem' '设置'
    Expand-Control (By-Name '设备与诊断')
    Wait-Until '设备身份及诊断入口' { (By-Id 'DeviceDetail').Current.Name -match 'N515C-1007' -and (By-Id 'ExportButton').Current.IsEnabled }
    Click-Control (By-Id 'ExportButton')
    Wait-Until '本地报告预览' { (By-Name '设备诊断报告') -and (By-Name '保存…') }
    Click-Control (By-Name '返回')
    Wait-Until '关闭报告预览' { !(By-Name '返回') }
    Open-Page 'LightingNav' '灯光'
    Wait-Until '灯光页跟随控件已恢复' { (By-Id 'LoadSwitch').Current.IsEnabled -and (By-Id 'MusicSwitch').Current.IsEnabled }
    (By-Id 'LoadSwitch').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Wait-Until '退出前启动负载跟随' { (By-Id 'FollowStatus').Current.Name -match '负载输出' }
    (By-Id 'MusicSwitch').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Wait-Until '退出前两种跟随同时运行' { (By-Id 'FollowStatus').Current.Name -match '负载输出.*音乐跟随中' }
    if (!$child.CloseMainWindow() -or !$child.WaitForExit(5000) -or $child.ExitCode -ne 0) {
        throw '跟随启用时关闭窗口失败。'
    }
    Write-Output 'PASS  跟随启用时正常退出'
    $store = @(Get-ChildItem -LiteralPath $env:ZOPENSTORM_DEMO_DATA -Recurse -Filter profiles.json)
    if ($store.Count -ne 1) { throw '找不到唯一的设备方案文件。' }
    $data = Get-Content -LiteralPath $store[0].FullName -Raw -Encoding utf8 | ConvertFrom-Json
    $path = Join-Path $env:SystemRoot 'System32/ping.exe'
    $data.Automatic = $true
    $data.Rules = @(@{ Path = $path; ProfileId = ($data.Profiles | Where-Object Name -eq '程序方案').Id; Enabled = $true })
    $data | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $store[0].FullName -Encoding utf8
    $child = Start-Process @start
    Wait-Until '重启演示应用' { $child.Refresh(); $child.MainWindowHandle -ne 0 }
    $window = $element::FromHandle($child.MainWindowHandle)
    Wait-Until '重启后恢复模块布局' {
        (By-Id 'HomeLoad').Current.Name -match '\d+%' -and (By-Name '风扇转速') -and
        (By-Name '显卡详情').Current.BoundingRectangle.Top -lt (By-Name '风扇转速').Current.BoundingRectangle.Top
    }
    Open-Page 'ProfilesNav' '配置'
    Wait-Until '手动保持跨重启有效' { (By-Id 'ProfileMode').Current.Name -match '手动覆盖' }
    $program = Start-Process -FilePath $path -ArgumentList '-n 90 127.0.0.1' -WindowStyle Hidden -PassThru
    Click-Control (By-Id 'ResumeAutomaticButton')
    Wait-Until '程序路径命中后应用关联方案' { (By-Id 'ProfileState').Current.Name -eq '当前 · 程序方案' -and (By-Id 'ProfileMode').Current.Name -eq '自动运行' }
    Open-Page 'LightingNav' '灯光'
    Wait-Until '程序方案颜色已回读' { (Value-Of (By-Id 'HexBox')) -eq '#ABCDEF' }
    Stop-Process -Id $program.Id
    Wait-Until '指定程序退出后恢复默认方案' { (Value-Of (By-Id 'HexBox')) -eq '#FF0000' }
} finally {
    if ($program -and !$program.HasExited) { Stop-Process -Id $program.Id }
    if (!$VerifyHardwareLogo) { $env:ZOPENSTORM_DEMO_DATA = $previousDemoRoot }
    if ($child -and !$child.HasExited) {
        [void]$child.CloseMainWindow()
        if (!$child.WaitForExit(5000)) { throw '演示窗口未能正常退出。' }
    }
}
