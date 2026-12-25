#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
[void][Windows.Forms.Application]::SetHighDpiMode('PerMonitorV2')
[Windows.Forms.Application]::EnableVisualStyles()

$buildRoot = Join-Path (Split-Path -Parent $PSScriptRoot) '.build'
$releaseRoot = Join-Path $buildRoot 'releases'
$releaseScript = Join-Path $PSScriptRoot 'Release.ps1'
$indexScript = Join-Path $PSScriptRoot 'Publish-UpdateIndex.ps1'
$readVersion = Join-Path $PSScriptRoot 'Get-ReleaseVersion.ps1'
. (Join-Path $PSScriptRoot 'Release-Output.ps1')
. (Join-Path $PSScriptRoot 'Release-CloudConfigWindow.ps1')
$buildNumberFile = Join-Path $buildRoot 'release-build-number.txt'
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
    param([string]$Title, [string[]]$Choices, [string]$Picker, [switch]$ConfigureCloud)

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
    $actions = $null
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
        $actions = $button
        if ($ConfigureCloud) {
            $edit = [Windows.Forms.Button]::new()
            $edit.Text = '配置云盘…'
            $edit.AutoSize = $true
            $edit.Tag = $control
            $edit.Add_Click({
                param($sender, $eventArgs)
                $saved = Show-ReleaseCloudConfiguration -Owner $form -Path $sender.Tag.Text.Trim()
                if ($saved) { $sender.Tag.Text = $saved }
            })
            $actions = [Windows.Forms.FlowLayoutPanel]::new()
            $actions.AutoSize = $true
            $actions.AutoSizeMode = 'GrowAndShrink'
            $actions.WrapContents = $false
            $actions.Margin = [Windows.Forms.Padding]::new(0)
            $actions.Controls.AddRange(@($edit, $button))
        }
        $layout.Controls.Add($actions, 2, $row)
    }
    else { $layout.SetColumnSpan($control, 2) }
    return @{ Input = $control; Controls = @($label, $control) + @($actions | Where-Object { $_ }) }
}

$version = Add-ReleaseField '本次版本'
$version.Input.PlaceholderText = '例如 1.0.0 或 1.0.0-beta.1'
$buildNumber = Add-ReleaseField 'Build 号'
$lastBuildNumber = 0
if ((Test-Path -LiteralPath $buildNumberFile -PathType Leaf) -and
    [int]::TryParse((Get-Content -LiteralPath $buildNumberFile -Raw -ErrorAction SilentlyContinue), [ref]$lastBuildNumber) -and
    $lastBuildNumber -ge 1 -and $lastBuildNumber -le 65535) {
    $buildNumber.Input.Text = [string]$lastBuildNumber
}
else { $buildNumber.Input.Text = '1' }
$arch = Add-ReleaseField '架构' @('x64 和 ARM64', 'x64', 'ARM64')
$config = Add-ReleaseField '发布配置（可选）' -Picker File -ConfigureCloud
$config.Input.Text = Get-DefaultReleaseConfig
$config.Input.PlaceholderText = '未指定配置时，OAuth 云盘在此构建中不可用'
$previous = Add-ReleaseField '上一版 GitHub 产物（可选）' -Picker Directory
$identity = Add-ReleaseField 'Store 包标识'
$publisher = Add-ReleaseField 'Store 发布者'
$publisherName = Add-ReleaseField 'Store 发布者显示名称'
$indexVersion = Add-ReleaseField '发布版本'
$indexVersion.Input.PlaceholderText = $version.Input.PlaceholderText
$feedAssets = Add-ReleaseField 'GitHub 产物目录'
$feedAssets.Input.ReadOnly = $true
$websitePublic = Add-ReleaseField '官网 public 目录'
$websitePublic.Input.ReadOnly = $true
$websitePublic.Input.Text = Get-ReleaseWebsitePublicDirectory
$packageFields = @($version, $buildNumber, $arch, $config, $previous, $identity, $publisher, $publisherName)
$indexFields = @($indexVersion, $feedAssets, $websitePublic)
$fields = $packageFields + $indexFields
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
$open.Enabled = $false
$status = [Windows.Forms.Label]::new()
$status.AutoSize = $true
$status.Anchor = 'Left'
$footer.Controls.AddRange(@($build, $open, $status))

$state = @{ Target = $null; Process = $null }

function Get-ArtifactDirectory {
    param([string]$Destination, [string]$Target)

    if (!$Destination) { return }
    $github = Join-Path $Destination 'github'
    $store = Join-Path $Destination 'store'
    switch ($Target) {
        'GitHub' { if (Get-ReleaseArtifact $github 'GitHub') { return $github } }
        'Store' { if (Get-ReleaseArtifact $store 'Store') { return $store } }
        'Both' {
            if ((Get-ReleaseArtifact $github 'GitHub') -and (Get-ReleaseArtifact $store 'Store')) { return $Destination }
        }
    }
}

function Update-OutputAction {
    param([string]$PublishedDestination)

    if ($state.Target -eq 'Index') {
        $versionName = $indexVersion.Input.Text.Trim()
        $artifactDirectory = Get-GitHubReleaseDirectory $releaseRoot $versionName
        $feedAssets.Input.Text = if ($artifactDirectory) { $artifactDirectory }
            elseif ($versionName -match $releaseVersionPattern) { '未找到该版本的 GitHub 产物' }
            else { '' }
        $output = Join-Path $websitePublic.Input.Text 'downloads/windows'
        $open.Tag = $output
        $open.Enabled = [bool](Get-ReleaseArtifact $output 'Index')
        $open.Text = '打开索引目录'
        $build.Text = '校验并提交索引'
        return
    }
    $versionName = $version.Input.Text.Trim()
    $number = 0
    $output = $null
    $willReplace = $false
    $destination = $PublishedDestination
    if (!$destination -and $state.Target -and $versionName -match $releaseVersionPattern -and
        [int]::TryParse($buildNumber.Input.Text, [ref]$number) -and $number -ge 1 -and $number -le 65535) {
        $destination = Get-ReleaseDestination $releaseRoot $versionName $number
    }
    if ($destination) {
        $output = Get-ArtifactDirectory $destination $state.Target
        $willReplace = $output -or ($state.Target -eq 'Both' -and
            ((Get-ArtifactDirectory $destination 'GitHub') -or (Get-ArtifactDirectory $destination 'Store')))
    }
    $open.Tag = $output
    $open.Enabled = [bool]$output
    $open.Text = if ($state.Process -and $output) { '打开上次产物' } else { '打开产物目录' }
    $build.Text = if ($willReplace) { '重新打包并覆盖' } else { '开始打包' }
}

function Open-ReleaseDirectory {
    param([string]$Destination, [string]$Target)

    try {
        if (!$Destination -or !(Test-Path -LiteralPath $Destination -PathType Container)) {
            throw '该产物目录尚未生成或已被移除。'
        }
        if ($Target -in 'GitHub', 'Store', 'Index') {
            $artifact = Get-ReleaseArtifact $Destination $Target
            if (!$artifact) { throw '目录中没有打包产物，请检查任务日志。' }
            Start-Process -FilePath (Join-Path $env:WINDIR 'explorer.exe') -ArgumentList ('/select,"' + $artifact.FullName + '"')
        }
        else { Invoke-Item -LiteralPath $Destination }
    }
    catch { [void][Windows.Forms.MessageBox]::Show($form, $_.Exception.Message, '无法打开产物目录') }
}

$tasks = [ordered]@{
    GitHub = '打包 GitHub 版本'
    Store = '打包 Microsoft Store 版本'
    Both = '同时打包 GitHub 和 Microsoft Store 版本'
    Index = '发布 Windows 更新索引'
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
        $log.Clear()
        $status.Text = ''
        $isIndex = $state.Target -eq 'Index'
        foreach ($control in $packageFields.Controls) { $control.Visible = !$isIndex }
        foreach ($control in $indexFields.Controls) { $control.Visible = $isIndex }
        $inputField = if ($isIndex) { $indexVersion.Input } else { $version.Input }
        if (!$isIndex -or !$inputField.Text) {
            try { $inputField.Text = & $readVersion }
            catch {
                $inputField.Clear()
                $status.Text = '无法读取项目版本，请输入本次版本'
                $log.Text = $_.Exception.Message
            }
        }
        if (!$isIndex) {
            foreach ($control in $previous.Controls) { $control.Visible = $state.Target -ne 'Store' }
            foreach ($control in $storeFields.Controls) { $control.Visible = $state.Target -ne 'GitHub' }
        }
        Update-OutputAction
        $menu.Hide()
        $layout.Show()
        $form.AcceptButton = $build
        $inputField.Select()
        $inputField.SelectAll()
    })
    $menu.Controls.Add($button)
}
$configureFromMenu = [Windows.Forms.Button]::new()
$configureFromMenu.Text = '配置云盘…'
$configureFromMenu.AutoSize = $true
$configureFromMenu.MinimumSize = [Drawing.Size]::new(340, 42)
$configureFromMenu.Margin = [Windows.Forms.Padding]::new(3, 12, 3, 3)
$configureFromMenu.Add_Click({
    $saved = Show-ReleaseCloudConfiguration -Owner $form
    if ($saved) { $config.Input.Text = $saved }
})
$menu.Controls.Add($configureFromMenu)
$openFromMenu = [Windows.Forms.Button]::new()
$openFromMenu.Text = '浏览所有版本'
$openFromMenu.AutoSize = $true
$openFromMenu.MinimumSize = [Drawing.Size]::new(340, 42)
$openFromMenu.Add_Click({
    $null = New-Item -Path $releaseRoot -ItemType Directory -Force
    Open-ReleaseDirectory $releaseRoot
})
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
    $publishedDestination = $null
    if ($state.Process.ExitCode -eq 0 -and (Test-Path -LiteralPath $state.Result -PathType Leaf)) {
        if ($state.Target -eq 'Index') { $status.Text = '索引已在本地提交' }
        else {
            $publishedDestination = ([string](Get-Content -LiteralPath $state.Result -Raw)).Trim()
            if (Get-ArtifactDirectory $publishedDestination $state.Target) {
                Set-Content -LiteralPath $buildNumberFile -Value $buildNumber.Input.Text.Trim() -ErrorAction SilentlyContinue
                if ($state.Target -ne 'Store') {
                    $indexVersion.Input.Text = $version.Input.Text.Trim()
                }
                $status.Text = '打包完成'
            }
            else { $status.Text = '未找到本次打包产物，请查看日志' }
        }
    }
    else { $status.Text = '任务失败，请查看日志' }
    if (Test-Path -LiteralPath $state.Result) { Remove-Item -LiteralPath $state.Result }
    $state.Process.Dispose()
    $state.Process = $null
    foreach ($control in $fields.Controls) { $control.Enabled = $true }
    $back.Enabled = $true
    $build.Enabled = $true
    Update-OutputAction -PublishedDestination $publishedDestination
})

$build.Add_Click({
    $isIndex = $state.Target -eq 'Index'
    if ($isIndex) {
        $script = $indexScript
        $versionName = $indexVersion.Input.Text.Trim()
        if ($versionName -notmatch $releaseVersionPattern) {
            $status.Text = '请输入有效的版本号，例如 1.0.1'
            $indexVersion.Input.Focus()
            return
        }
        if (!(Get-GitHubReleaseDirectory $releaseRoot $versionName)) {
            Update-OutputAction
            $status.Text = '请先打包该版本的 GitHub 产物'
            return
        }
        if (!(Test-Path -LiteralPath $websitePublic.Input.Text -PathType Container)) {
            $status.Text = '找不到官网 public 目录'
            return
        }
        $options = @{ Version = $versionName }
    }
    else {
        $script = $releaseScript
        $versionName = $version.Input.Text.Trim()
        if ($versionName -notmatch $releaseVersionPattern) {
            $status.Text = '请输入有效的版本号'
            $version.Input.Focus()
            return
        }
        $number = 0
        if (![int]::TryParse($buildNumber.Input.Text, [ref]$number) -or $number -lt 1 -or $number -gt 65535) {
            $status.Text = 'Build 号须为 1 到 65535 的整数'
            $buildNumber.Input.Focus()
            return
        }
        $options = @{ Version = $versionName; BuildNumber = [string]$number; Target = $state.Target; ReleaseConfig = $config.Input.Text.Trim() }
        if ($arch.Input.SelectedIndex -ne 0) { $options.Architecture = $arch.Input.Text }
        if ($state.Target -ne 'Store') { $options.PreviousReleaseDirectory = $previous.Input.Text }
        if ($state.Target -ne 'GitHub') {
            $options.StoreIdentityName = $identity.Input.Text
            $options.StorePublisher = $publisher.Input.Text
            $options.StorePublisherDisplayName = $publisherName.Input.Text
        }
    }

    $null = New-Item -Path $buildRoot -ItemType Directory -Force
    $state.Result = Join-Path $buildRoot ('release-result-' + [guid]::NewGuid().ToString('N') + '.txt')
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
    foreach ($argument in @('-NoLogo', '-NoProfile', '-NonInteractive', '-File', $script, '-ResultPath', $state.Result)) {
        $start.ArgumentList.Add($argument)
    }
    foreach ($option in $options.GetEnumerator()) {
        if (!$option.Value -and $option.Key -ne 'ReleaseConfig') { continue }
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
        $status.Text = if ($isIndex) { '正在校验 GitHub 发布包…' } else { '正在打包…' }
        Update-OutputAction
        $timer.Start()
    }
    catch {
        $log.Text = $_.Exception.Message
        $status.Text = '无法启动任务'
    }
})
$version.Input.Add_TextChanged({ Update-OutputAction })
$buildNumber.Input.Add_TextChanged({ Update-OutputAction })
$indexVersion.Input.Add_TextChanged({ Update-OutputAction })
$open.Add_Click({ Open-ReleaseDirectory $open.Tag $state.Target })
$form.Add_FormClosing({
    param($sender, $eventArgs)
    if ($state.Process -and $eventArgs.CloseReason -eq 'UserClosing') {
        $eventArgs.Cancel = $true
        $status.Text = '任务完成后可关闭窗口'
    }
})

if ($MyInvocation.InvocationName -ne '.') {
    try { [void]$form.ShowDialog() }
    finally { $timer.Dispose(); $form.Dispose() }
}
