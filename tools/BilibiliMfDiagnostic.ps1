param(
    [string]$PlayerLog = (Join-Path $env:USERPROFILE ('AppData\LocalLow\Inutan\' + [char]0x5F00 + [char]0x653E + [char]0x7A7A + [char]0x95F4 + '\Player.log')),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\artifacts\screen-black-diagnostic'),
    [switch]$SkipNative,
    [switch]$Capture,
    [switch]$SkipDownload,
    [int]$MaxDownloadMiB = 128
)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$OutputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).Path
# Do not emit the URL: its random path is a local capability token.
$logStream = [System.IO.File]::Open($PlayerLog,[System.IO.FileMode]::Open,[System.IO.FileAccess]::Read,[System.IO.FileShare]::ReadWrite)
$logReader = New-Object System.IO.StreamReader($logStream)
try { $logText = $logReader.ReadToEnd() } finally { $logReader.Dispose() }
$candidates = [regex]::Matches($logText, 'http://127\.0\.0\.1:[0-9]+/[A-Fa-f0-9]+/video\.mp4')
if ($candidates.Count -eq 0) { throw 'No loopback video URL found in Player.log.' }
$videoUrl = $candidates[$candidates.Count - 1].Value
$uri = [uri]$videoUrl
Write-Output ('Local proxy port: {0}; URL path redacted' -f $uri.Port)
Add-Type -AssemblyName System.Net.Http
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class BilibiliMfProbe {
    [DllImport("mfplat.dll", ExactSpelling=true)] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll", ExactSpelling=true)] private static extern int MFShutdown();
    [DllImport("mf.dll", ExactSpelling=true)] private static extern int MFCreateSourceResolver(out IMFSourceResolver resolver);
    [ComImport, Guid("FBE5A32D-A497-4B61-BB85-97B1A848A6E3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSourceResolver {
        [PreserveSig] int CreateObjectFromURL([MarshalAs(UnmanagedType.LPWStr)] string url, uint flags, IntPtr props, out int objectType, [MarshalAs(UnmanagedType.IUnknown)] out object value);
    }
    [ComImport, Guid("279A808D-AEC7-40C8-9C6B-A6B492C78A66"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaSource {
        [PreserveSig] int GetEvent(uint flags, out IntPtr value);
        [PreserveSig] int BeginGetEvent(IntPtr callback, IntPtr state);
        [PreserveSig] int EndGetEvent(IntPtr result, out IntPtr value);
        [PreserveSig] int QueueEvent(int type, IntPtr extendedType, int status, IntPtr value);
        [PreserveSig] int GetCharacteristics(out uint value);
        [PreserveSig] int CreatePresentationDescriptor(out IntPtr value);
        [PreserveSig] int Start(IntPtr descriptor, IntPtr timeFormat, IntPtr position);
        [PreserveSig] int Stop();
        [PreserveSig] int Pause();
        [PreserveSig] int Shutdown();
    }
    public sealed class Result {
        public string HRESULT;
        public int ObjectType;
        public string Stage;
        public long ElapsedMs;
    }
    public static Result Resolve(string url, uint flags) {
        var r = new Result();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        IMFSourceResolver resolver=null; object source=null;
        int startup = MFStartup(0x00020070, 0);
        r.Stage="MFStartup"; r.HRESULT="0x"+unchecked((uint)startup).ToString("X8");
        if(startup<0) return r;
        try {
            int hr=MFCreateSourceResolver(out resolver);
            r.Stage="MFCreateSourceResolver"; r.HRESULT="0x"+unchecked((uint)hr).ToString("X8");
            if(hr<0) return r;
            int objectType;
            hr=resolver.CreateObjectFromURL(url,flags,IntPtr.Zero,out objectType,out source);
            r.Stage="CreateObjectFromURL"; r.HRESULT="0x"+unchecked((uint)hr).ToString("X8"); r.ObjectType=objectType;
            return r;
        } catch(COMException e) {
            r.HRESULT="0x"+unchecked((uint)e.ErrorCode).ToString("X8"); return r;
        } finally {
            if(source!=null) {
                var media=source as IMFMediaSource;
                if(media!=null) media.Shutdown();
                Marshal.ReleaseComObject(source);
            }
            if(resolver!=null) Marshal.ReleaseComObject(resolver);
            MFShutdown(); timer.Stop(); r.ElapsedMs=timer.ElapsedMilliseconds;
        }
    }
}
'@
$handler = New-Object System.Net.Http.HttpClientHandler
$handler.UseProxy = $false
$client = New-Object System.Net.Http.HttpClient($handler)
$client.Timeout = [TimeSpan]::FromSeconds(45)
$report = [ordered]@{ recordedAt=[DateTimeOffset]::Now.ToString('o'); port=$uri.Port; url='[loopback token redacted]'; probes=@(); native=@(); download=$null }
function Probe-Http([string]$Name, [string]$Method, [string]$Range) {
    $request = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::new($Method), $videoUrl)
    if ($Range) { $null = $request.Headers.TryAddWithoutValidation('Range', $Range) }
    $response=$null
    try {
        $response=$client.SendAsync($request,[System.Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
        $body = New-Object byte[] 64
        $count=0
        if ($Method -eq 'GET') {
            $stream=$response.Content.ReadAsStreamAsync().GetAwaiter().GetResult()
            while($count -lt 64) { $n=$stream.Read($body,$count,64-$count); if($n -eq 0){break}; $count+=$n }
        }
        $ascii=[Text.Encoding]::ASCII.GetString($body,0,$count) -replace '[^\x20-\x7e]', '.'
        $result=[ordered]@{ name=$Name; status=[int]$response.StatusCode; contentType=[string]$response.Content.Headers.ContentType; contentLength=$response.Content.Headers.ContentLength; contentRange=[string]$response.Content.Headers.ContentRange; transferEncoding=[string]$response.Headers.TransferEncoding; acceptRanges=[string]$response.Headers.AcceptRanges; bytesRead=$count; prefixHex=([BitConverter]::ToString($body,0,$count)); prefixAscii=$ascii }
    } catch { $result=[ordered]@{ name=$Name; errorType=$_.Exception.GetType().FullName } }
    finally { if($response){$response.Dispose()}; $request.Dispose() }
    $script:report.probes += $result
    Write-Output ($result | ConvertTo-Json -Compress)
}
try {
    Probe-Http 'HEAD' 'HEAD' $null
    Probe-Http 'GET bytes=0-63' 'GET' 'bytes=0-63'
    Probe-Http 'GET bytes=0-' 'GET' 'bytes=0-'
    Probe-Http 'GET without range' 'GET' $null
    if (!$SkipNative) {
        foreach($mode in @(1,2)) {
            Write-Output ('Starting native URL resolution flags={0}; token redacted' -f $mode)
            $native=[BilibiliMfProbe]::Resolve($videoUrl,[uint32]$mode)
            $item=[ordered]@{ source='loopback HTTP'; flags=$mode; result=$native }
            $report.native += $item
            Write-Output ($item | ConvertTo-Json -Depth 4 -Compress)
        }
    }
    if ($Capture -and !$SkipNative) {
        Add-Type -Path (Join-Path $PSScriptRoot 'BilibiliMfCapture.cs')
        foreach($mode in @(@('transparent',$false,$false),@('normalize-headers',$true,$false),@('head-fallback',$false,$true),@('both',$true,$true))) {
            $logPath=Join-Path $OutputDirectory ('mf-headers-'+$mode[0]+'.log')
            $captureProxy=New-Object BilibiliMfCapture($videoUrl,$logPath,[bool]$mode[1],[bool]$mode[2])
            try {
                $native=[BilibiliMfProbe]::Resolve($captureProxy.Url,1)
                $item=[ordered]@{ source=('capture relay '+$mode[0]); flags=1; result=$native }
                $report.native += $item
                Write-Output ($item | ConvertTo-Json -Depth 4 -Compress)
            } finally { $captureProxy.Dispose() }
        }
    }
    if (!$SkipDownload) {
        $response=$null
        $destination=Join-Path $OutputDirectory 'proxy-response.mp4'
        try {
            $response=$client.GetAsync($videoUrl,[System.Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
            if (!$response.IsSuccessStatusCode) { throw 'Download HTTP failed' }
            $length=$response.Content.Headers.ContentLength
            if($length -and $length -gt ($MaxDownloadMiB*1MB)) { throw 'Media exceeds configured download cap' }
            $stream=$response.Content.ReadAsStreamAsync().GetAwaiter().GetResult()
            $file=[System.IO.File]::Create($destination)
            $total=0L; $buffer=New-Object byte[] 65536
            try {
                while(($n=$stream.Read($buffer,0,$buffer.Length)) -gt 0) {
                    $total+=$n
                    if($total -gt ($MaxDownloadMiB*1MB)) { throw 'Media exceeds configured download cap' }
                    $file.Write($buffer,0,$n)
                }
            } finally { $file.Dispose() }
            $report.download=[ordered]@{ complete=$true; bytes=$total; expectedLength=$length; file='proxy-response.mp4' }
            Write-Output ($report.download | ConvertTo-Json -Compress)
            if(!$SkipNative) {
                $native=[BilibiliMfProbe]::Resolve($destination,1)
                $item=[ordered]@{ source='downloaded local file'; flags=1; result=$native }
                $report.native += $item
                Write-Output ($item | ConvertTo-Json -Depth 4 -Compress)
            }
        } catch {
            $report.download=[ordered]@{ complete=$false; errorType=$_.Exception.GetType().FullName }
            Write-Output ($report.download | ConvertTo-Json -Compress)
        } finally { if($response){$response.Dispose()} }
    }
} finally {
    $client.Dispose(); $handler.Dispose()
    $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'mf-diagnostic.json') -Encoding UTF8
}
