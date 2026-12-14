param(
    [Parameter(Mandatory = $true)][ValidatePattern('^[a-f0-9]{32}$')][string]$Marker,
    [Parameter(Mandatory = $true)][int]$ParentId,
    [Parameter(Mandatory = $true)][long]$ParentStarted
)

# Run independently of the exact notification UI Automation poll.
$ErrorActionPreference = 'Stop'
$probeParent = Get-Process -Id $ParentId
if ($probeParent.StartTime.ToUniversalTime().Ticks -ne $ParentStarted) { exit 2 }
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing, System.Runtime.WindowsRuntime
$null = [Windows.Media.Ocr.OcrEngine,Windows.Foundation,ContentType=WindowsRuntime]
$null = [Windows.Media.Ocr.OcrResult,Windows.Foundation,ContentType=WindowsRuntime]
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
$noticeOcr = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
if (!$noticeOcr) { throw 'visual-ocr-language-unavailable' }
$noticeAsTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -eq 'AsTask' -and $_.IsGenericMethodDefinition -and
    $_.GetGenericArguments().Length -eq 1 -and $_.GetParameters().Length -eq 1
} | Select-Object -First 1

function Wait-VisualOperation($operation, [type]$type) {
    $task = $noticeAsTask.MakeGenericMethod($type).Invoke($null, @($operation))
    if (!$task.Wait(1600)) { throw 'visual-ocr-timeout' }
    $task.Result
}

function Test-NoticeRegion([Drawing.Rectangle]$work, [string]$marker) {
    $width = [Math]::Min(750, $work.Width)
    $height = [Math]::Min(640, $work.Height)
    $bitmap = New-Object Drawing.Bitmap $width,$height
    $encoded = New-Object IO.MemoryStream
    $memory = [Windows.Storage.Streams.InMemoryRandomAccessStream]::new()
    try {
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        try { $graphics.CopyFromScreen($work.Right-$width,$work.Bottom-$height,0,0,$bitmap.Size) }
        finally { $graphics.Dispose() }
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
        try {
            $result = Wait-VisualOperation ($noticeOcr.RecognizeAsync($pixels)) ([Windows.Media.Ocr.OcrResult])
            $compact = ($result.Text -replace '\s', '').ToLowerInvariant()
            # Long AUMID-derived test tokens can wrap or be truncated in a banner.
            foreach ($index in @(0, 8, 16, 24)) {
                if ($compact.Contains($marker.Substring($index, 8))) { return $true }
            }
        } finally { $pixels.Dispose() }
    } finally {
        $memory.Dispose()
        $encoded.Dispose()
        $bitmap.Dispose()
    }
    return $false
}

function Test-NoticeVisualMarker([string]$marker) {
    foreach ($screen in [Windows.Forms.Screen]::AllScreens) {
        if ($probeParent.HasExited) { return $false }
        if (Test-NoticeRegion $screen.WorkingArea $marker) { return $true }
    }
    return $false
}

$deadline = [DateTime]::UtcNow.AddSeconds(30)
while (!$probeParent.HasExited -and [DateTime]::UtcNow -lt $deadline) {
    $observed = Test-NoticeVisualMarker $Marker
    [Console]::WriteLine($(if ($observed) { 'seen' } else { 'not-seen' }))
    if ($observed) { break }
    Start-Sleep -Milliseconds 250
}
exit 0
