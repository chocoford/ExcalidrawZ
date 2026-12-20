#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
[void][Windows.Forms.Application]::SetHighDpiMode('PerMonitorV2')
[Windows.Forms.Application]::EnableVisualStyles()

$buildRoot = Join-Path (Split-Path -Parent $PSScriptRoot) '.build'
$releaseRoot = Join-Path $buildRoot 'releases'
$releaseScript = Join-Path $PSScriptRoot 'Release.ps1'
$readVersion = Join-Path $PSScriptRoot 'Get-ReleaseVersion.ps1'
$form = [Windows.Forms.Form]::new()
$form.Text = 'ExcalidrawZ 发布'
$form.ClientSize = [Drawing.Size]::new(676, 560)
$form.MinimumSize = [Drawing.Size]::new(590, 510)
$form.StartPosition = 'CenterScreen'
$form.AutoScaleMode = 'Dpi'
$form.Font = [Drawing.Font]::new('Segoe UI', 10)
$form.Icon = [Drawing.Icon]::new((Join-Path $PSScriptRoot '../src/ExcalidrawZ.App/Assets/AppIcon.ico'))

$menu = [Windows.Forms.FlowLayoutPanel]::new()
$menu.Dock = 'Fill'
$menu.Padding = [Windows.Forms.Padding]::new(16)
$menu.FlowDirection = 'TopDown'
$menu.WrapContents = $false
$menuHeader = [Windows.Forms.Label]::new()
$menuHeader.Text = '选择发布任务'
$menuHeader.AutoSize = $true
$menuHeader.Font = [Drawing.Font]::new($form.Font.FontFamily, [single]13, [Drawing.FontStyle]::Bold)
$menuHeader.Margin = [Windows.Forms.Padding]::new(3, 3, 3, 12)
$menu.Controls.Add($menuHeader)
$form.Controls.Add($menu)

$layout = [Windows.Forms.TableLayoutPanel]::new()
$layout.Dock = 'Fill'
$layout.Padding = [Windows.Forms.Padding]::new(16)
$layout.ColumnCount = 3
[void]$layout.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('AutoSize'))
[void]$layout.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('Percent', 100))
[void]$layout.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('AutoSize'))
$form.Controls.Add($layout)
$layout.Hide()

$navigation = [Windows.Forms.FlowLayoutPanel]::new()
$navigation.AutoSize = $true
$navigation.Dock = 'Fill'
$navigation.Margin = [Windows.Forms.Padding]::new(0, 0, 0, 8)
$back = [Windows.Forms.Button]::new()
$back.Text = '返回'
$back.AutoSize = $true
$taskHeading = [Windows.Forms.Label]::new()
$taskHeading.Anchor = 'Left'
$taskHeading.AutoSize = $true
$taskHeading.Font = $menuHeader.Font
$navigation.Controls.AddRange(@($back, $taskHeading))
$row = $layout.RowCount++
[void]$layout.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize'))
$layout.Controls.Add($navigation, 0, $row)
$layout.SetColumnSpan($navigation, 3)

function Add-ReleaseField {
    param([string]$Title, [string[]]$Choices, [string]$Picker)

    $row = $layout.RowCount++
    [void]$layout.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize'))
    $label = [Windows.Forms.Label]::new()
    $label.Text = $Title
    $label.AutoSize = $true
    $label.Anchor = 'Left'
    $label.Margin = [Windows.Forms.Padding]::new(0, 0, 12, 0)
    if ($Choices) {
        $control = [Windows.Forms.ComboBox]::new()
        $control.DropDownStyle = 'DropDownList'
        $control.Items.AddRange($Choices)
        $control.SelectedIndex = 0
    }
    else { $control = [Windows.Forms.TextBox]::new() }
    $control.AccessibleName = $Title
    $control.Anchor = 'Left,Right'
    $layout.Controls.Add($label, 0, $row)
    $layout.Controls.Add($control, 1, $row)
    $button = $null
    if ($Picker) {
        $button = [Windows.Forms.Button]::new()
        $button.Text = '浏览…'
        $button.AutoSize = $true
        $button.Tag = @{ Control = $control; Picker = $Picker }
        $button.Add_Click({
            param($sender, $eventArgs)
            $dialog = if ($sender.Tag.Picker -eq 'File') { [Windows.Forms.OpenFileDialog]::new() }
                else { [Windows.Forms.FolderBrowserDialog]::new() }
            try {
                if ($dialog -is [Windows.Forms.OpenFileDialog]) {
                    $dialog.Filter = 'JSON 文件 (*.json)|*.json'
                    $dialog.FileName = $sender.Tag.Control.Text
                }
                else { $dialog.SelectedPath = $sender.Tag.Control.Text }
                if ($dialog.ShowDialog($form) -eq 'OK') {
                    $sender.Tag.Control.Text = if ($dialog -is [Windows.Forms.OpenFileDialog]) { $dialog.FileName }
                        else { $dialog.SelectedPath }
                }
            }
            finally { $dialog.Dispose() }
        })
        $layout.Controls.Add($button, 2, $row)
    }
    else { $layout.SetColumnSpan($control, 2) }
    return @{ Input = $control; Controls = @($label, $control) + @($button | Where-Object { $_ }) }
}

$version = Add-ReleaseField '本次版本'
$version.Input.PlaceholderText = '例如 1.0.0 或 1.0.0-beta.1'
$arch = Add-ReleaseField '架构' @('x64 和 ARM64', 'x64', 'ARM64')
$config = Add-ReleaseField '发布配置（可选）' -Picker File
$previous = Add-ReleaseField '上一版 GitHub 产物（可选）' -Picker Directory
$identity = Add-ReleaseField 'Store 包标识'
$publisher = Add-ReleaseField 'Store 发布者'
$publisherName = Add-ReleaseField 'Store 发布者显示名称'
$fields = @($version, $arch, $config, $previous, $identity, $publisher, $publisherName)
$storeFields = @($identity, $publisher, $publisherName)

$log = [Windows.Forms.TextBox]::new()
$log.Multiline = $true
$log.ReadOnly = $true
$log.ScrollBars = 'Both'
$log.WordWrap = $false
$log.Dock = 'Fill'
$log.Margin = [Windows.Forms.Padding]::new(0, 12, 0, 8)
$log.AccessibleName = '打包日志'
$row = $layout.RowCount++
[void]$layout.RowStyles.Add([Windows.Forms.RowStyle]::new('Percent', 100))
$layout.Controls.Add($log, 0, $row)
$layout.SetColumnSpan($log, 3)

$footer = [Windows.Forms.FlowLayoutPanel]::new()
$footer.AutoSize = $true
$footer.Dock = 'Fill'
$footer.FlowDirection = 'RightToLeft'
$footer.WrapContents = $false
$row = $layout.RowCount++
[void]$layout.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize'))
$layout.Controls.Add($footer, 0, $row)
$layout.SetColumnSpan($footer, 3)
$build = [Windows.Forms.Button]::new()
$build.Text = '开始打包'
$build.AutoSize = $true
$open = [Windows.Forms.Button]::new()
$open.Text = '打开产物目录'
$open.AutoSize = $true
$status = [Windows.Forms.Label]::new()
$status.AutoSize = $true
$status.Anchor = 'Left'
$footer.Controls.AddRange(@($build, $open, $status))

$state = @{ Target = $null; Process = $null; Destination = $null }

function Open-ReleaseDirectory {
    param([string]$Destination)

    try {
        if (!$Destination -or !(Test-Path -LiteralPath $Destination -PathType Container)) {
            $Destination = $releaseRoot
            $null = New-Item -Path $Destination -ItemType Directory -Force
        }
        Invoke-Item -LiteralPath $Destination
    }
    catch { [void][Windows.Forms.MessageBox]::Show($form, $_.Exception.Message, '无法打开产物目录') }
}

$tasks = [ordered]@{
    GitHub = '打包 GitHub 版本'
    Store = '打包 Microsoft Store 版本'
    Both = '同时打包 GitHub 和 Microsoft Store 版本'
}
foreach ($task in $tasks.GetEnumerator()) {
    $button = [Windows.Forms.Button]::new()
    $button.Text = $task.Value
    $button.Tag = $task.Key
    $button.AutoSize = $true
    $button.MinimumSize = [Drawing.Size]::new(340, 42)
    $button.Add_Click({
        param($sender, $eventArgs)
        $state.Target = $sender.Tag
        $taskHeading.Text = $sender.Text
        $state.Destination = $null
        $log.Clear()
        $status.Text = ''
        try { $version.Input.Text = & $readVersion }
        catch {
            $version.Input.Clear()
            $status.Text = '无法读取项目版本，请输入本次版本'
            $log.Text = $_.Exception.Message
        }
        foreach ($control in $previous.Controls) { $control.Visible = $state.Target -ne 'Store' }
        foreach ($control in $storeFields.Controls) { $control.Visible = $state.Target -ne 'GitHub' }
        $menu.Hide()
        $layout.Show()
        $form.AcceptButton = $build
        $version.Input.Select()
        $version.Input.SelectAll()
    })
    $menu.Controls.Add($button)
}
$openFromMenu = [Windows.Forms.Button]::new()
$openFromMenu.Text = $open.Text
$openFromMenu.AutoSize = $true
$openFromMenu.MinimumSize = [Drawing.Size]::new(340, 42)
$openFromMenu.Margin = [Windows.Forms.Padding]::new(3, 12, 3, 3)
$openFromMenu.Add_Click({ Open-ReleaseDirectory $releaseRoot })
$menu.Controls.Add($openFromMenu)
$form.AcceptButton = $menu.Controls[1]
$back.Add_Click({
    $state.Target = $null
    $layout.Hide()
    $menu.Show()
    $form.AcceptButton = $menu.Controls[1]
    $menu.Controls[1].Select()
})

$timer = [Windows.Forms.Timer]::new()
$timer.Interval = 150
$timer.Add_Tick({
    $lines = [Collections.Generic.List[string]]::new()
    foreach ($stream in @('stdout', 'stderr')) {
        $reader = if ($stream -eq 'stdout') { $state.Process.StandardOutput } else { $state.Process.StandardError }
        for ($count = 0; $count -lt 100 -and $state[$stream] -and $state[$stream].IsCompleted; $count++) {
            $line = $state[$stream].GetAwaiter().GetResult()
            $state[$stream] = if ($null -ne $line) { $reader.ReadLineAsync() }
            if ($null -ne $line) { $lines.Add($line) }
        }
    }
    if ($lines.Count) { $log.AppendText(($lines -join [Environment]::NewLine) + [Environment]::NewLine) }
    if (!$state.Process.HasExited -or $state.stdout -or $state.stderr) { return }

    $timer.Stop()
    if ($state.Process.ExitCode -eq 0 -and (Test-Path -LiteralPath $state.Result)) {
        $state.Destination = (Get-Content -LiteralPath $state.Result -Raw).TrimEnd([char[]]"`r`n")
        $status.Text = '打包完成'
    }
    else { $status.Text = '打包失败，请查看日志' }
    if (Test-Path -LiteralPath $state.Result) { Remove-Item -LiteralPath $state.Result }
    $state.Process.Dispose()
    $state.Process = $null
    foreach ($control in $fields.Controls) { $control.Enabled = $true }
    $back.Enabled = $true
    $build.Enabled = $true
})

$build.Add_Click({
    if (!$version.Input.Text.Trim()) {
        $status.Text = '请输入版本号'
        $version.Input.Focus()
        return
    }

    $null = New-Item -Path $buildRoot -ItemType Directory -Force
    $state.Result = Join-Path $buildRoot ('release-result-' + [guid]::NewGuid().ToString('N') + '.txt')
    $state.Destination = $null
    $log.Clear()
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = Join-Path $PSHOME 'pwsh.exe'
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [Text.Encoding]::UTF8
    $start.StandardErrorEncoding = [Text.Encoding]::UTF8
    $start.Environment['DOTNET_CLI_FORCE_UTF8_ENCODING'] = '1'
    $releaseTarget = $state.Target
    foreach ($argument in @('-NoLogo', '-NoProfile', '-NonInteractive', '-File', $releaseScript,
        '-Version', $version.Input.Text.Trim(), '-Target', $releaseTarget, '-ResultPath', $state.Result)) {
        $start.ArgumentList.Add($argument)
    }
    $options = @{ ReleaseConfig = $config.Input.Text }
    if ($arch.Input.SelectedIndex -ne 0) { $options.Architecture = $arch.Input.Text }
    if ($releaseTarget -ne 'Store') { $options.PreviousReleaseDirectory = $previous.Input.Text }
    if ($releaseTarget -ne 'GitHub') {
        $options.StoreIdentityName = $identity.Input.Text
        $options.StorePublisher = $publisher.Input.Text
        $options.StorePublisherDisplayName = $publisherName.Input.Text
    }
    foreach ($option in $options.GetEnumerator()) {
        if (!$option.Value) { continue }
        $start.ArgumentList.Add("-$($option.Key)")
        $start.ArgumentList.Add($option.Value)
    }

    try {
        $state.Process = [Diagnostics.Process]::Start($start)
        $state.stdout = $state.Process.StandardOutput.ReadLineAsync()
        $state.stderr = $state.Process.StandardError.ReadLineAsync()
        foreach ($control in $fields.Controls) { $control.Enabled = $false }
        $back.Enabled = $false
        $build.Enabled = $false
        $status.Text = '正在打包…'
        $timer.Start()
    }
    catch {
        $log.Text = $_.Exception.Message
        $status.Text = '无法启动打包'
    }
})
$open.Add_Click({ Open-ReleaseDirectory $state.Destination })
$form.Add_FormClosing({
    param($sender, $eventArgs)
    if ($state.Process -and $eventArgs.CloseReason -eq 'UserClosing') {
        $eventArgs.Cancel = $true
        $status.Text = '打包完成后可关闭窗口'
    }
})

if ($MyInvocation.InvocationName -ne '.') {
    try { [void]$form.ShowDialog() }
    finally { $timer.Dispose(); $form.Dispose() }
}
