param(
    [Parameter(Mandatory = $true)][ValidatePattern('^[a-f0-9]{32}$')][string]$Marker,
    [Parameter(Mandatory = $true)][int]$ParentId,
    [Parameter(Mandatory = $true)][long]$ParentStarted,
    [Parameter(Mandatory = $true)][string]$FinalSweepSignal
)

# Run independently of the exact notification UI Automation poll.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'windows-notification-text.ps1')
$probeParent = Get-Process -Id $ParentId
if ($probeParent.StartTime.ToUniversalTime().Ticks -ne $ParentStarted) { exit 2 }
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing, System.Runtime.WindowsRuntime
$null = [Windows.Media.Ocr.OcrEngine,Windows.Foundation,ContentType=WindowsRuntime]
$null = [Windows.Media.Ocr.OcrResult,Windows.Foundation,ContentType=WindowsRuntime]
$null = [Windows.Media.Ocr.OcrLine,Windows.Foundation,ContentType=WindowsRuntime]
$null = [Windows.Media.Ocr.OcrWord,Windows.Foundation,ContentType=WindowsRuntime]
$null = [Windows.Globalization.Language,Windows.Globalization,ContentType=WindowsRuntime]
$null = [Windows.Storage.Streams.InMemoryRandomAccessStream,Windows.Storage.Streams,ContentType=WindowsRuntime]
$null = [Windows.Storage.Streams.DataWriter,Windows.Storage.Streams,ContentType=WindowsRuntime]
$null = [Windows.Graphics.Imaging.BitmapDecoder,Windows.Graphics.Imaging,ContentType=WindowsRuntime]
$null = [Windows.Graphics.Imaging.SoftwareBitmap,Windows.Graphics.Imaging,ContentType=WindowsRuntime]

Add-Type -Namespace ShortcutExpert -Name VisualProbe -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")]
public static extern bool SetProcessDpiAwarenessContext(System.IntPtr context);

[System.Runtime.InteropServices.DllImport("kernel32.dll")]
private static extern uint WaitForSingleObject(System.IntPtr handle, uint milliseconds);

public static void WatchParent(System.Diagnostics.Process parent) {
    var handle = parent.Handle;
    var watcher = new System.Threading.Thread(() => {
        if (WaitForSingleObject(handle, uint.MaxValue) == 0)
            System.Environment.Exit(2);
        System.GC.KeepAlive(parent);
    }) { IsBackground = true };
    watcher.Start();
}
'@
[ShortcutExpert.VisualProbe]::WatchParent($probeParent)
[void][ShortcutExpert.VisualProbe]::SetProcessDpiAwarenessContext([IntPtr](-4))
function Get-NoticeOcr {
    $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage([Windows.Globalization.Language]::new('ja-JP'))
    if ($engine) {
        [Console]::WriteLine('japanese-ocr-available')
        return $engine
    }
    [Console]::WriteLine('japanese-ocr-unavailable')
    $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
    if (!$engine) { throw 'visual-ocr-language-unavailable' }
    return $engine
}

$noticeOcr = Get-NoticeOcr
$canReadJapaneseBody = $noticeOcr.RecognizerLanguage.LanguageTag.StartsWith('ja')
$noticeAsTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -eq 'AsTask' -and $_.IsGenericMethodDefinition -and
    $_.GetGenericArguments().Length -eq 1 -and $_.GetParameters().Length -eq 1
} | Select-Object -First 1

function Wait-VisualOperation($operation, [type]$type) {
    $task = $noticeAsTask.MakeGenericMethod($type).Invoke($null, @($operation))
    if (!$task.Wait(1600)) { throw 'visual-ocr-timeout' }
    $task.Result
}

function Normalize-NoticeText([string]$text) {
    ($text.Normalize([Text.NormalizationForm]::FormKC) -replace '\s', '').ToLowerInvariant()
}

function Test-AdjacentNoticeLines($titleLine, $bodyLine) {
    $titleWord = $titleLine.Words | Select-Object -First 1
    $bodyWord = $bodyLine.Words | Select-Object -First 1
    if (!$titleWord -or !$bodyWord) { return $false }
    $titleRect = $titleWord.BoundingRect
    $bodyRect = $bodyWord.BoundingRect
    $distance = $bodyRect.Y - $titleRect.Y
    return [Math]::Abs($bodyRect.X - $titleRect.X) -le 24 -and $distance -gt 0 -and
        $distance -le [Math]::Max(36, 3 * [Math]::Max($titleRect.Height, $bodyRect.Height))
}

function Find-DetachedNoticeMarker($frame, [int]$index, [string]$prefix) {
    foreach ($direction in @(-1, 1)) {
        $neighbor = $index + $direction
        if ($neighbor -lt 0) { continue }
        if ($neighbor -ge $frame.Text.Count) { continue }
        $expected = if ($direction -lt 0) { 'shortcutexperte2e' + $prefix } else { $prefix }
        if (!$frame.Text[$neighbor].StartsWith($expected, [StringComparison]::Ordinal)) { continue }
        $top = [Math]::Min($index, $neighbor)
        $bottom = [Math]::Max($index, $neighbor)
        if (Test-AdjacentNoticeLines $frame.Lines[$top] $frame.Lines[$bottom]) { return $bottom + 1 }
    }
    return -1
}

function Find-NoticeBody($frame, [int]$index, [string]$title, [string]$prefix) {
    $line = $frame.Text[$index]
    if ($line.StartsWith($title + $prefix, [StringComparison]::Ordinal)) { return $index + 1 }
    if ($line -cne $title) { return -1 }
    Find-DetachedNoticeMarker $frame $index $prefix
}

function Test-NoticeBody($frame, [int]$titleIndex, [int]$bodyIndex, [string]$expected) {
    if (!$canReadJapaneseBody) { return $false }
    if ($bodyIndex -ge $frame.Text.Count) { return $false }
    if ($frame.Text[$bodyIndex] -cne $expected) { return $false }
    Test-AdjacentNoticeLines $frame.Lines[$titleIndex] $frame.Lines[$bodyIndex]
}

function Read-NoticeOperationEvidence($frame, [string]$prefix, [string]$operation) {
    $title = Normalize-NoticeText $noticeText[$operation].Title
    $body = Normalize-NoticeText $noticeText[$operation].Body
    for ($i = 0; $i -lt $frame.Text.Count; $i++) {
        $bodyIndex = Find-NoticeBody $frame $i $title $prefix
        if ($bodyIndex -lt 0) { continue }
        "title-$operation"
        if (Test-NoticeBody $frame $i $bodyIndex $body) { $operation }
    }
}

function Read-VisualNoticeEvidence([object[]]$lines, [string]$marker) {
    $frame = @{ Lines = $lines; Text = @($lines | ForEach-Object { Normalize-NoticeText $_.Text }) }
    $text = $frame.Text -join ''
    if (!(@(0, 8, 16, 24 | Where-Object { $text.Contains($marker.Substring($_, 8)) }).Count)) { return }
    'seen'
    foreach ($operation in @('W03', 'W04')) { Read-NoticeOperationEvidence $frame $marker.Substring(0, 8) $operation }
}

function Read-NoticeBitmap([Drawing.Bitmap]$bitmap) {
    $encoded = New-Object IO.MemoryStream
    $memory = [Windows.Storage.Streams.InMemoryRandomAccessStream]::new()
    try {
        $bitmap.Save($encoded, [Drawing.Imaging.ImageFormat]::Png)
        $writer = [Windows.Storage.Streams.DataWriter]::new($memory)
        try {
            $writer.WriteBytes($encoded.ToArray())
            $null = Wait-VisualOperation ($writer.StoreAsync()) ([uint32])
            $null = $writer.DetachStream()
        } finally { $writer.Dispose() }
        $memory.Seek(0)
        $decoder = Wait-VisualOperation ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($memory)) ([Windows.Graphics.Imaging.BitmapDecoder])
        $pixels = Wait-VisualOperation ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
        try { Wait-VisualOperation ($noticeOcr.RecognizeAsync($pixels)) ([Windows.Media.Ocr.OcrResult]) }
        finally { $pixels.Dispose() }
    } finally {
        $memory.Dispose()
        $encoded.Dispose()
    }
}

function Test-NoticeRegion([Drawing.Rectangle]$work, [string]$marker) {
    $width = [Math]::Min(750, $work.Width)
    $height = [Math]::Min(640, $work.Height)
    $bitmap = New-Object Drawing.Bitmap $width,$height
    try {
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        try { $graphics.CopyFromScreen($work.Right-$width,$work.Bottom-$height,0,0,$bitmap.Size) }
        finally { $graphics.Dispose() }
        $result = Read-NoticeBitmap $bitmap
        Read-VisualNoticeEvidence @($result.Lines | ForEach-Object { $_ }) $marker
    } finally {
        $bitmap.Dispose()
    }
}

function Publish-NoticeFrame($readings, $checked) {
    [Console]::WriteLine($(if ($readings -contains 'seen') { 'seen' } else { 'not-seen' }))
    foreach ($evidence in @('title-W03', 'title-W04', 'W03', 'W04')) {
        if ($checked[$evidence]) { continue }
        if ($readings -notcontains $evidence) { continue }
        $checked[$evidence] = $true
        [Console]::WriteLine($evidence)
    }
}

function Measure-NoticeDisplays([string]$marker, $checked) {
    foreach ($screen in [Windows.Forms.Screen]::AllScreens) {
        if ($probeParent.HasExited) { return }
        $readings = @(Test-NoticeRegion $screen.WorkingArea $marker)
        Publish-NoticeFrame $readings $checked
    }
}

function Watch-NoticeFrames([string]$marker) {
    $deadline = [DateTime]::UtcNow.AddSeconds(48)
    $checked = @{}
    while (!$probeParent.HasExited -and [DateTime]::UtcNow -lt $deadline) {
        $finalSweep = Test-Path -LiteralPath $FinalSweepSignal
        Measure-NoticeDisplays $marker $checked
        if ($finalSweep) { return $true }
        Start-Sleep -Milliseconds 250
    }
    return $false
}
if (Watch-NoticeFrames $Marker) { [Console]::WriteLine('observation-complete') }
exit 0
