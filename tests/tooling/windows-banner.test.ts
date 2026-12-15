import { execFileSync } from "node:child_process";
import test from "node:test";

void test(
  "only an unobscured Shell toast with the fixture sender, exact title and adjacent body counts",
  { skip: process.platform !== "win32" },
  () => {
    execFileSync(
      "powershell.exe",
      [
        "-NoProfile",
        "-NonInteractive",
        "-ExecutionPolicy",
        "RemoteSigned",
        "-Command",
        String.raw`
          $ErrorActionPreference = 'Stop'
          foreach ($script in Get-ChildItem -LiteralPath ./scripts/acceptance -Filter 'windows-notification-*.ps1') {
              $parseErrors = $null
              $null = [Management.Automation.Language.Parser]::ParseFile($script.FullName, [ref]$null, [ref]$parseErrors)
              if ($parseErrors) { throw ('invalid Windows PowerShell script: ' + $script.Name) }
          }
          . ./scripts/acceptance/windows-notification-text.ps1
          . ./scripts/acceptance/windows-notification-banner.ps1
          $nonce = 'fixture'
          function Node($id, $name, $children) {
              @{ automationId = $id; name = $name; children = $children; isOffscreen = $false
                 x = 10; y = 5; width = 60; height = 10; type = 'Text' }
          }
          function Check($expected) {
              $found = @(Get-BannerEvidence $root $nonce $noticeText $hit)
              if (($found -join ',') -cne $expected) { throw ('unexpected toast match: ' + $expected) }
          }
          $hit = { $true }
          $sender = Node SenderName 'Shortcut Expert E2E fixture'
          $title = Node Title $noticeText.W03.Title
          $message = Node MessageText $noticeText.W03.Body
          $toast = Node NormalToastView '' @($sender, $title, $message)
          $toast.className = 'FlexibleToastView'
          $toast.type = 'Window'
          $root = Node ToastCenterScrollViewer '' @($toast)
          Check W03
          $message.name = $noticeText.W04.Body
          Check ''
          $title.name = $noticeText.W04.Title
          Check W04
          $hit = { param($element) $element -ne $message }
          Check ''
          $hit = { $true }
          $message.isOffscreen = $true
          Check ''
          $message.isOffscreen = $false
          $sender.name = 'Shortcut Expert E2E old'
          Check ''
          $sender.name = 'Shortcut Expert E2E fixture'
          $title.name += 'suffix'
          Check ''
          $title.name = $noticeText.W04.Title
          $root.automationId = 'NotificationCenterGrid'
          Check ''
          $root.automationId = 'ToastCenterScrollViewer'
          $toast.children = @($sender, $title)
          $root.children += Node NormalToastView '' @($message)
          Check ''

          function CheckCenter($expected) {
              $found = @(Get-CenterEvidence $group $nonce $noticeText $hit)
              if (($found -join ',') -cne $expected) { throw ('wrong center row: ' + $expected) }
          }
          $header = Node Title 'Shortcut Expert E2E fixture'
          $row = Node Item '' @($title,$message)
          $row.type = 'ListItem'
          $row.className = 'ListViewItem'
          $group = Node Group '' @($header,$row)
          $group.type = 'Group'
          $group.className = 'ListViewHeaderItem'
          CheckCenter W04
          $hit = { param($element) $element -ne $title }
          CheckCenter ''
          $hit = { param($element) $element -ne $message }
          CheckCenter ''
          $hit = { $true }
          $header.name = 'Shortcut Expert E2E old'
          CheckCenter ''
          $header.name = 'Shortcut Expert E2E fixture'
          $row.isOffscreen = $true
          CheckCenter ''
          $row.isOffscreen = $false
          $other = $row.Clone()
          $other.children = @($message)
          $row.children = @($title)
          $group.children += $other
          CheckCenter ''

          $nonce = [guid]::NewGuid().ToString('N')
          $id = "local.shortcut-expert-e2e.$nonce"
          . ./scripts/acceptance/windows-notification-registration.ps1
          if (!(Test-ProbeId)) { throw 'fresh fixture rejected' }
          $id = 'local.window-shortcut-coach'
          if (Test-ProbeId) { throw 'ordinary sender admitted' }
          if (Test-SenderLeaf settings 1 @('LastNotificationAddedTime')) { throw 'nested sender data' }
          if (Test-SenderLeaf settings 0 @('Enabled')) { throw 'custom sender data' }
          if (Test-SenderLeaf unknown 0 @()) { throw 'unknown sender leaf' }
          if (!(Test-SenderLeaf settings 0 @('LastNotificationAddedTime','PeriodicNotificationCount'))) { throw 'test metadata' }
          if (!(Test-SenderLeaf backup 0 @('appType','Setting','wnsId'))) { throw 'test backup' }

          . ./scripts/acceptance/windows-notification-driver.ps1
          $mode = '--isolated-notification-probe'
          $id = 'COACH_E2E_NOTIFICATION_ID'
          foreach ($old in @('--os-notification-acceptance', $mode, $id, '')) {
              if (Test-ProbeIsolation $old) { throw 'unisolated application allowed' }
          }
          if (!(Test-ProbeIsolation "$mode $id")) { throw 'test package rejected' }
        `,
      ],
      { windowsHide: true },
    );
  },
);
