# system: Windows integration (windows/To Do.md "system"). macOS has no vocabulary for these;
# the commands are the system area's own (Mosaic.Core/WindowsIntegration/SystemAutomation.cs and
# Mosaic.App/Features/System/SystemIntegration.cs): defaultBrowserStatus, registerDefault,
# unregisterDefault, notify, notifyActivate, taskbarProgress, activate, activationPayload,
# jumpList, virtualDesktop, simulateDrop, contextMenuTest, iconGallery; dump key "system".
# Checks also look at Windows itself (registry, fonts, a second Mosaic process).

$script:SystemTestName = 'MosaicE2E'   # throwaway registration name: never Mosaic's own

Register-Scenario -Area system -Name 'Fluent icon font available and used' -Tags smoke -Todo 'Fluent icons everywhere (Segoe Fluent Icons; Segoe MDL2 Assets on Windows 10)' -Body {
    Add-Type -AssemblyName System.Drawing
    $families = @((New-Object System.Drawing.Text.InstalledFontCollection).Families | ForEach-Object { $_.Name })
    $fluent = $families -contains 'Segoe Fluent Icons'
    $mdl2 = $families -contains 'Segoe MDL2 Assets'
    Write-Step "installed: Segoe Fluent Icons $fluent, Segoe MDL2 Assets $mdl2"
    $state = Get-MosaicState
    $null = Require-Field $state 'system' -Owner 'system'
    Write-Step "system.iconFont: $((Get-Field $state 'system.iconFont') | ConvertTo-Json -Compress)"
    $font = [string](Get-Field $state 'system.iconFont.name')
    Assert-True ($font -eq 'Segoe Fluent Icons' -or $font -eq 'Segoe MDL2 Assets') "Mosaic uses a Fluent icon font ($font)"
    Invoke-Mosaic 'iconGallery' 'show' | Out-Null
    Start-Sleep -Milliseconds 800
    $null = Save-Screenshot 'icon-gallery'
    Invoke-Mosaic 'iconGallery' 'close' | Out-Null
}

Register-Scenario -Area system -Name 'default-browser registration: register, status, unregister (throwaway name)' -Todo 'Set as default browser (registration, URL and file activation)' -Body {
    $out = New-OutputPath 'register-default.json'
    $reply = Invoke-Mosaic 'registerDefault' $script:SystemTestName -Out $out
    Write-Step "status: $((Get-Field $reply 'status') | ConvertTo-Json -Compress -Depth 4)"
    Assert-True ((Get-Field $reply 'status.registered') -eq $true) 'the registration is written'
    $apps = Get-ItemProperty -LiteralPath 'Registry::HKEY_CURRENT_USER\Software\RegisteredApplications' -ErrorAction SilentlyContinue
    $names = @()
    if ($apps) { $names = @($apps.PSObject.Properties | Where-Object { $_.Name -notlike 'PS*' } | ForEach-Object { $_.Name }) }
    Write-Step "HKCU RegisteredApplications: $($names -join ', ')"
    Assert-True ($names -contains $script:SystemTestName) 'Windows lists it under RegisteredApplications (HKCU)'
    $reply = Invoke-Mosaic 'unregisterDefault' $script:SystemTestName
    Assert-True ((Get-Field $reply 'status.registered') -ne $true) 'unregistering removes it'
}

Register-Scenario -Area system -Name 'URL and file activation reach the running window' -Todo 'Set as default browser (registration, URL and file activation)' -Body {
    $file = Join-Path (Get-MosaicSession).LogDirectory 'activation-test.html'
    Write-TextFile $file '<!doctype html><html><head><meta charset="utf-8"><title>Mosaic File Activation</title></head><body>file</body></html>'
    $payload = Invoke-Mosaic 'activationPayload' "`"$file`" --new-tab"
    Write-Step "parsed: $((Get-Field $payload 'request') | ConvertTo-Json -Compress)"
    Invoke-Mosaic 'activate' (Get-TestUrl '/page?title=Mosaic%20Activated%20Url') | Out-Null
    $null = Wait-State 'the URL open in the window' -TimeoutSeconds (Get-E2EConfig).LoadSeconds -Condition { param($s)
        @(@(Get-Field $s 'tabs') | Where-Object { (Get-Field $_ 'title') -eq 'Mosaic Activated Url' }).Count -gt 0 }
    # The real path: a second Mosaic.exe with the file hands it over and exits.
    $saved = $env:MOSAIC_DATA_DIR
    $env:MOSAIC_DATA_DIR = (Get-MosaicSession).DataDirectory
    try { $second = Start-Process -FilePath (Get-E2EConfig).AppPath -ArgumentList @("`"$file`"") -PassThru; $null = $second.Handle }
    finally { $env:MOSAIC_DATA_DIR = $saved }
    if (-not $second.WaitForExit(20000)) { Stop-Process -Id $second.Id -Force -ErrorAction SilentlyContinue; throw 'the second Mosaic did not hand the file over and exit within 20 s' }
    $null = Wait-State 'the file open in the running window' -TimeoutSeconds (Get-E2EConfig).LoadSeconds -Condition { param($s)
        @(@(Get-Field $s 'tabs') | Where-Object { (Get-Field $_ 'title') -eq 'Mosaic File Activation' }).Count -gt 0 }
}

Register-Scenario -Area system -Name 'notifications, taskbar progress, jump list' -Todo 'Notifications (app notifications), jump list, taskbar integration' -Body {
    $reply = Invoke-Mosaic 'notify' 'Mosaic E2E|A notification from the end-to-end suite'
    Write-Step "notify: $((Get-Field $reply 'result') | ConvertTo-Json -Compress)"
    Invoke-Mosaic 'taskbarProgress' 'normal:0.4' | Out-Null
    $state = Wait-State 'taskbar progress reported' -TimeoutSeconds 10 -Condition { param($s) $null -ne (Get-Field $s 'system.taskbar') }
    Write-Step "taskbar: $((Get-Field $state 'system.taskbar') | ConvertTo-Json -Compress -Depth 4)"
    $null = Save-Screenshot 'taskbar-progress'
    Invoke-Mosaic 'taskbarProgress' 'none' | Out-Null
    $jump = Invoke-Mosaic 'jumpList'
    Write-Step "jump list: $((Get-Field $jump 'status') | ConvertTo-Json -Compress)"
    Invoke-Mosaic 'notifyActivate' 'area=automation;action=open' -AllowError | Out-Null
    Write-Step "notifications: $((Get-Field (Get-MosaicState) 'system.notifications') | ConvertTo-Json -Compress -Depth 4)"
}

Register-Scenario -Area system -Name 'drag and drop of links, text and files (drop pipeline)' -Todo 'Native context menus; drag and drop of links, text and files; virtual desktops behave' -Body {
    $count = @(Get-Field (Get-MosaicState) 'tabs').Count
    $drop = @{ link = (Get-TestUrl '/page?title=Mosaic%20Dropped%20Link') } | ConvertTo-Json -Compress
    $reply = Invoke-Mosaic 'simulateDrop' $drop
    Write-Step "drop: $($reply | ConvertTo-Json -Compress -Depth 4)"
    $null = Wait-State 'the dropped link opened' -TimeoutSeconds (Get-E2EConfig).LoadSeconds -Condition { param($s)
        @(@(Get-Field $s 'tabs') | Where-Object { (Get-Field $_ 'title') -eq 'Mosaic Dropped Link' }).Count -gt 0 }
    Write-Step "tabs $count -> $(@(Get-Field (Get-MosaicState) 'tabs').Count)"
}

Register-Scenario -Area system -Name 'native context menu and virtual desktops' -Todo 'Native context menus; drag and drop of links, text and files; virtual desktops behave' -Body {
    Invoke-Mosaic 'contextMenuTest' '' | Out-Null
    Start-Sleep -Milliseconds 800
    $state = Get-MosaicState
    Write-Step "contextMenu: $((Get-Field $state 'system.contextMenu') | ConvertTo-Json -Compress)"
    $null = Save-Screenshot 'context-menu'
    Invoke-Mosaic 'contextMenuTest' 'close' | Out-Null
    $desktop = Invoke-Mosaic 'virtualDesktop'
    Write-Step "virtual desktop: $((Get-Field $desktop 'virtualDesktop') | ConvertTo-Json -Compress)"
}
