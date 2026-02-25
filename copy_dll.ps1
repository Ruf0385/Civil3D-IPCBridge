$src = "C:\TempCivil3D\bin\Release\net8.0-windows\Civil3DIPCBridge.dll"
$dst = "C:\TempCivil3D\publish\Civil3DIPCBridge_current.dll"
$built = Get-Item $src
Write-Host "Built: $($built.LastWriteTime)"
Copy-Item $src $dst -Force
$md5 = (Get-FileHash $dst -Algorithm MD5).Hash
$ts = (Get-Item $dst).LastWriteTime
Write-Host "SUCCESS: DLL copied to $dst"
Write-Host "MD5: $md5"
Write-Host "Timestamp: $ts"
