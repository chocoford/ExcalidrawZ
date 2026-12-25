function Read-ReleaseCloudConfiguration {
    param([string]$Path)

    if (!(Test-Path -LiteralPath $Path)) { return [ordered]@{} }
    try { $configuration = Get-Content -LiteralPath $Path -Raw -ErrorAction Stop | ConvertFrom-Json -AsHashtable }
    catch { throw '无法读取发布配置。请确认文件可访问，且内容是有效的 JSON。' }
    if ($configuration -isnot [Collections.IDictionary]) { throw '发布配置必须是一个 JSON 对象。' }
    return $configuration
}

function Save-ReleaseCloudConfiguration {
    param([string]$Path, [Collections.IDictionary]$Fields)

    if ([bool]$Fields['GOOGLE_DRIVE_CLIENT_ID'] -ne [bool]$Fields['GOOGLE_DRIVE_CLIENT_SECRET']) {
        throw '请同时填写 Google Drive 的客户端 ID 和 Secret，或将两者都留空。'
    }
    $configuration = Read-ReleaseCloudConfiguration $Path
    $changed = !(Test-Path -LiteralPath $Path -PathType Leaf)
    foreach ($key in $Fields.Keys) {
        $value = $Fields[$key]
        if ($value -and $configuration[$key] -cne $value) {
            $configuration[$key] = $value
            $changed = $true
        }
        elseif (!$value -and $configuration.Contains($key)) {
            [void]$configuration.Remove($key)
            $changed = $true
        }
    }
    if (!$changed) { return }

    $temporary = "$Path.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $Path))
        $json = $configuration | ConvertTo-Json -Depth 100 -WarningAction Stop -ErrorAction Stop
        [IO.File]::WriteAllText($temporary, $json + [Environment]::NewLine)
        if (Test-Path -LiteralPath $Path -PathType Leaf) {
            [IO.File]::Replace($temporary, $Path, [NullString]::Value)
        }
        else { [IO.File]::Move($temporary, $Path) }
    }
    catch { throw '无法保存发布配置。请确认当前账户可以写入该目录。' }
    finally { if (Test-Path -LiteralPath $temporary -PathType Leaf) { Remove-Item -LiteralPath $temporary } }
}

function Show-ReleaseCloudConfiguration {
    param([Windows.Forms.Form]$Owner, [string]$Path)

    $default = Get-DefaultReleaseConfig -IncludeMissing
    try {
        $pathToEdit = if ($Path) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path) } else { $default }
        $configDirectory = Split-Path -Parent $default
        if ($pathToEdit -in (Join-Path $configDirectory 'Secrets.json'), (Join-Path $configDirectory 'Secrets.example.json')) {
            throw '请选择单独的发布配置文件。此窗口会保存发布所用的云盘设置。'
        }
        $configuration = Read-ReleaseCloudConfiguration $pathToEdit
    }
    catch {
        [void][Windows.Forms.MessageBox]::Show($Owner, $_.Exception.Message, '无法打开云盘配置',
            [Windows.Forms.MessageBoxButtons]::OK, [Windows.Forms.MessageBoxIcon]::Warning)
        return
    }

    $dialog = New-ReleaseCloudConfigurationDialog -Owner $Owner -Path $pathToEdit -Configuration $configuration
    try {
        if ($dialog.ShowDialog($Owner) -eq 'OK') { return $pathToEdit }
    }
    finally { $dialog.Dispose() }
}

function New-ReleaseCloudConfigurationDialog {
    param([Windows.Forms.Form]$Owner, [string]$Path, [Collections.IDictionary]$Configuration)

    $dialog = [Windows.Forms.Form]::new()
    try {
        $dialog.Text = '配置云盘'
        $dialog.ClientSize = [Drawing.Size]::new(678, 315)
        $dialog.MinimumSize = [Drawing.Size]::new(590, 354)
        $dialog.StartPosition = 'CenterParent'
        $dialog.AutoScaleMode = 'Dpi'
        $dialog.Font = $Owner.Font
        $dialog.Icon = $Owner.Icon
        $dialog.MinimizeBox = $false
        $dialog.MaximizeBox = $false
        $dialog.ShowInTaskbar = $false

        $table = [Windows.Forms.TableLayoutPanel]::new()
        $table.Dock = 'Fill'
        $table.AutoScroll = $true
        $table.Padding = [Windows.Forms.Padding]::new(16)
        $table.ColumnCount = 3
        [void]$table.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('AutoSize'))
        [void]$table.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('Percent', 100))
        [void]$table.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('AutoSize'))
        $dialog.Controls.Add($table)

        $fields = [ordered]@{
            Path = '发布配置文件'
            ONEDRIVE_CLIENT_ID = 'OneDrive 客户端 ID'
            ONEDRIVE_REDIRECT_URI = 'OneDrive 回调 URI（可选）'
            DROPBOX_APP_KEY = 'Dropbox App Key'
            DROPBOX_REDIRECT_URI = 'Dropbox 回调 URI（可选）'
            GOOGLE_DRIVE_CLIENT_ID = 'Google Drive 客户端 ID'
            GOOGLE_DRIVE_CLIENT_SECRET = 'Google Drive 客户端 Secret'
        }
        $inputs = [ordered]@{}
        foreach ($field in $fields.GetEnumerator()) {
            $key = $field.Key
            $row = $table.RowCount++
            [void]$table.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize'))
            $label = [Windows.Forms.Label]::new()
            $label.Text = $field.Value
            $label.Anchor = 'Left'
            $label.AutoSize = $true
            $text = [Windows.Forms.TextBox]::new()
            $text.AccessibleName = $field.Value
            $text.Anchor = 'Left,Right'
            $text.Text = if ($key -eq 'Path') { $Path } else { [string]$Configuration[$key] }
            if ($key -eq 'Path') { $text.ReadOnly = $true }
            else { $inputs[$key] = $text }
            $table.Controls.Add($label, 0, $row)
            $table.Controls.Add($text, 1, $row)
            if ($key -eq 'GOOGLE_DRIVE_CLIENT_SECRET') {
                $text.UseSystemPasswordChar = $true
                $show = [Windows.Forms.CheckBox]::new()
                $show.Text = '显示'
                $show.AccessibleName = '显示 Google Drive 客户端 Secret'
                $show.AutoSize = $true
                $show.Anchor = 'Left'
                $show.Tag = $text
                $show.Add_CheckedChanged({
                    param($sender, $eventArgs)
                    $sender.Tag.UseSystemPasswordChar = !$sender.Checked
                })
                $table.Controls.Add($show, 2, $row)
            }
            else { $table.SetColumnSpan($text, 2) }
        }

        $footer = [Windows.Forms.FlowLayoutPanel]::new()
        $footer.Dock = 'Fill'
        $footer.AutoSize = $true
        $footer.FlowDirection = 'RightToLeft'
        $footer.Margin = [Windows.Forms.Padding]::new(0, 12, 0, 0)
        $row = $table.RowCount++
        [void]$table.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize'))
        $table.Controls.Add($footer, 0, $row)
        $table.SetColumnSpan($footer, 3)

        $cancel = [Windows.Forms.Button]::new()
        $cancel.Text = '取消'
        $cancel.AutoSize = $true
        $cancel.DialogResult = 'Cancel'
        $save = [Windows.Forms.Button]::new()
        $save.Text = '保存'
        $save.AutoSize = $true
        $save.Tag = @{ Dialog = $dialog; Inputs = $inputs; Path = $Path }
        $save.Add_Click({
            param($sender, $eventArgs)
            $editor = $sender.Tag
            try {
                $values = [ordered]@{}
                foreach ($entry in $editor.Inputs.GetEnumerator()) { $values[$entry.Key] = $entry.Value.Text.Trim() }
                Save-ReleaseCloudConfiguration $editor.Path $values
                $editor.Dialog.DialogResult = 'OK'
            }
            catch {
                [void][Windows.Forms.MessageBox]::Show($editor.Dialog, $_.Exception.Message, '无法保存云盘配置',
                    [Windows.Forms.MessageBoxButtons]::OK, [Windows.Forms.MessageBoxIcon]::Warning)
            }
        })
        $footer.Controls.AddRange(@($save, $cancel))
        $dialog.AcceptButton = $save
        $dialog.CancelButton = $cancel

        return $dialog
    }
    catch { $dialog.Dispose(); throw }
}
