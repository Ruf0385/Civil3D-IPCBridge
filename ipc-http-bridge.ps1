Add-Type -AssemblyName System.Web

$listener = New-Object System.Net.HttpListener
$listener.Prefixes.Add("http://127.0.0.1:8765/")
$listener.Start()
Write-Host "Civil3D IPC HTTP bridge listening on http://127.0.0.1:8765/"

$cli = "C:\TempCivil3D\publish\Civil3DIPCCLI.exe"

while ($listener.IsListening) {
$ctx = $listener.GetContext()
try {
$req = $ctx.Request
$res = $ctx.Response
$res.ContentType = "application/json"

if ($req.HttpMethod -ne "POST") {
$bytes = [Text.Encoding]::UTF8.GetBytes('{"ok":false,"error":"POST required"}')
$res.StatusCode = 405
$res.OutputStream.Write($bytes,0,$bytes.Length)
$res.Close()
continue
}

$reader = New-Object IO.StreamReader($req.InputStream, $req.ContentEncoding)
$body = $reader.ReadToEnd()
$reader.Close()

if ([string]::IsNullOrWhiteSpace($body)) {
$body = '{"op":"get_context","payload":{},"dryRun":false}'
}

$arg = $body.Replace('"','\"')
$output = & $cli $arg 2>&1
$text = ($output | Out-String).Trim()

if ([string]::IsNullOrWhiteSpace($text)) {
$text = '{"ok":false,"error":"No response from CLI"}'
}

$bytes = [Text.Encoding]::UTF8.GetBytes($text)
$res.StatusCode = 200
$res.OutputStream.Write($bytes,0,$bytes.Length)
$res.Close()
}
catch {
$msg = '{"ok":false,"error":' + (ConvertTo-Json $_.Exception.Message -Compress) + '}'
$bytes = [Text.Encoding]::UTF8.GetBytes($msg)
$ctx.Response.StatusCode = 500
$ctx.Response.OutputStream.Write($bytes,0,$bytes.Length)
$ctx.Response.Close()
}
}
