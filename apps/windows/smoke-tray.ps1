# SlopTank modification notice: added or changed by SlopTank on 2026-12-28.
# Drive the installed notification icon using the disposable runner's desktop.
param(
    [Parameter(Mandatory = $true)][string]$Action,
    [Parameter(Mandatory = $true)][string]$Evidence
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class SmokeDesktop
{
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string className, string windowName);
}
'@

$script:desktop = [System.Windows.Automation.AutomationElement]::RootElement
$script:condition = [System.Windows.Automation.Condition]::TrueCondition
$script:installedTray = Join-Path $env:ProgramFiles 'Showcellar\Server\ShowcellarTray.exe'
$script:trayProcess = @(Get-Process ShowcellarTray | Where-Object Path -eq $script:installedTray)
if ($script:trayProcess.Count -ne 1) {
    throw "Expected one running $script:installedTray. Found $($script:trayProcess.Count)."
}
$script:trayId = $script:trayProcess[0].Id

function Match-Property($Property, $Value) {
    [System.Windows.Automation.PropertyCondition]::new($Property, $Value)
}

function First-Visible($Root, $Selector, [string]$NamePattern) {
    if (!$Root) { return }
    foreach ($element in $Root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $Selector)) {
        if ($NamePattern -and $element.Current.Name -notmatch $NamePattern) { continue }
        if ($element.Current.IsEnabled -and !$element.Current.IsOffscreen -and !$element.Current.BoundingRectangle.IsEmpty) {
            return $element
        }
    }
}

function Await-Control($Description, [scriptblock]$Find) {
    $deadline = (Get-Date).AddSeconds(35)
    do {
        $element = & $Find
        if ($element) { return $element }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    throw "No visible $Description on desktop session $((Get-Process -Id $PID).SessionId), tray PID $script:trayId."
}

function Focus-Point($Element) {
    $bounds = $Element.Current.BoundingRectangle
    $x = [int]($bounds.Left + $bounds.Width / 2)
    $y = [int]($bounds.Top + $bounds.Height / 2)
    if (!$Element.Current.IsEnabled -or $Element.Current.IsOffscreen) {
        throw "Cannot click '$($Element.Current.Name)' at $bounds."
    }
    if (![SmokeDesktop]::SetCursorPos($x, $y)) {
        throw "Could not move pointer to '$($Element.Current.Name)' at $bounds."
    }
}

function Click-Control($Element, [switch]$Right) {
    Focus-Point $Element
    $description = "$($Element.Current.Name) at $($Element.Current.BoundingRectangle)"
    $down, $up = if ($Right) { 0x08, 0x10 } else { 0x02, 0x04 }
    [SmokeDesktop]::mouse_event($down, 0, 0, 0, [UIntPtr]::Zero)
    [SmokeDesktop]::mouse_event($up, 0, 0, 0, [UIntPtr]::Zero)
    Write-Output "Clicked visible $description"
}

function Capture-Desktop {
    $bounds = [Windows.Forms.SystemInformation]::VirtualScreen
    $bitmap = New-Object Drawing.Bitmap $bounds.Width, $bounds.Height
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen($bounds.Left, $bounds.Top, 0, 0, $bitmap.Size)
        $bitmap.Save($Evidence, [Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

function Open-TrayMenu {
    $name = [System.Windows.Automation.AutomationElement]::NameProperty
    $windowClass = [System.Windows.Automation.AutomationElement]::ClassNameProperty
    $trayBar = Await-Control 'the Windows taskbar' {
        $script:desktop.FindFirst([System.Windows.Automation.TreeScope]::Children, (Match-Property $windowClass 'Shell_TrayWnd'))
    }
    $iconSelector = Match-Property $name 'Showcellar'
    $icon = First-Visible $trayBar $iconSelector
    if (!$icon) {
        $automationId = [System.Windows.Automation.AutomationElement]::AutomationIdProperty
        $overflowSelector = [System.Windows.Automation.AndCondition]::new([System.Windows.Automation.Condition[]] @(
            (Match-Property $windowClass 'SystemTray.NormalButton'),
            (Match-Property $automationId 'SystemTrayIcon')
        ))
        try {
            $more = Await-Control 'the taskbar hidden-icons button' {
                $buttons = @($trayBar.FindAll([System.Windows.Automation.TreeScope]::Descendants, $script:condition) |
                    Where-Object { $_.Current.IsEnabled -and !$_.Current.IsOffscreen -and !$_.Current.BoundingRectangle.IsEmpty })
                $named = @($buttons | Where-Object { $_.Current.Name -match 'hidden icons|notification chevron|show notification icons' })
                if ($named.Count -eq 1) { return $named[0] }
                $trayButtons = @($trayBar.FindAll([System.Windows.Automation.TreeScope]::Descendants, $overflowSelector) |
                    Where-Object { $_.Current.IsEnabled -and !$_.Current.IsOffscreen -and !$_.Current.BoundingRectangle.IsEmpty })
                if ($trayButtons.Count -eq 1) { return $trayButtons[0] }
            }
        } catch {
            foreach ($control in $trayBar.FindAll([System.Windows.Automation.TreeScope]::Descendants, $script:condition)) {
                $current = $control.Current
                Write-Host "Taskbar: '$($current.Name)' class '$($current.ClassName)' id '$($current.AutomationId)' at $($current.BoundingRectangle)"
            }
            throw
        }
        Click-Control $more
        $overflow = Await-Control 'the notification overflow window' {
            # The XAML flyout is a separate window and its UI Automation provider can have a different PID.
            foreach ($class in 'TopLevelWindowForOverflowXamlIsland', 'NotifyIconOverflowWindow') {
                $handle = [SmokeDesktop]::FindWindow($class, $null)
                if ($handle -ne [IntPtr]::Zero) {
                    $window = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
                    if (!$window.Current.IsOffscreen -and !$window.Current.BoundingRectangle.IsEmpty) { return $window }
                }
            }
        }
        try {
            $icon = Await-Control 'the Showcellar notification icon' {
                First-Visible $overflow $script:condition '^Showcellar\b'
            }
        } catch {
            foreach ($control in $overflow.FindAll([System.Windows.Automation.TreeScope]::Descendants, $script:condition)) {
                $current = $control.Current
                Write-Host "Overflow: '$($current.Name)' class '$($current.ClassName)' id '$($current.AutomationId)' at $($current.BoundingRectangle)"
            }
            throw
        }
    }
    Click-Control $icon -Right
}

$name = [System.Windows.Automation.AutomationElement]::NameProperty
$processId = [System.Windows.Automation.AutomationElement]::ProcessIdProperty
$controlType = [System.Windows.Automation.AutomationElement]::ControlTypeProperty
try {
    if ($Action -eq 'Dismiss setup error') {
        $dialogSelector = [System.Windows.Automation.AndCondition]::new([System.Windows.Automation.Condition[]] @(
            (Match-Property $name 'Showcellar'),
            (Match-Property $processId $script:trayId),
            (Match-Property $controlType ([System.Windows.Automation.ControlType]::Window))
        ))
        $dialog = Await-Control 'the Showcellar setup error dialog' {
            First-Visible $script:desktop $dialogSelector
        }
        $labels = @($dialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $script:condition) |
            ForEach-Object { $_.Current.Name })
        if (($labels -join ' ') -notmatch '23') {
            throw "Setup error dialog did not report the helper exit code 23. Visible text: $labels"
        }
        $button = Await-Control 'the setup error OK button' {
            First-Visible $dialog (Match-Property $name 'OK')
        }
        Capture-Desktop
        Click-Control $button
    } else {
        Open-TrayMenu
        $menuSelector = [System.Windows.Automation.AndCondition]::new([System.Windows.Automation.Condition[]] @(
            (Match-Property $name $Action),
            (Match-Property $processId $script:trayId)
        ))
        $item = Await-Control "the Showcellar tray menu item '$Action'" {
            First-Visible $script:desktop $menuSelector
        }
        Capture-Desktop
        Click-Control $item
    }
} catch {
    $failure = $_
    try { Capture-Desktop } catch { Write-Warning "Desktop screenshot failed: $_" }
    throw $failure
}
