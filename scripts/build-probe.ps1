$ErrorActionPreference = 'Stop'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'Install MSVC x64 build tools.' }
$vc = (Get-ChildItem "$vs\VC\Tools\MSVC" -Directory | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1).FullName
$kit = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots').KitsRoot10
$sdk = (Get-ChildItem "$kit\Include" -Directory -Filter '10.*' | Where-Object { Test-Path "$($_.FullName)\um\tdh.h" } | Sort-Object {[version]$_.Name} -Descending | Select-Object -First 1).Name
$native=Join-Path $PSScriptRoot '..\native'
Push-Location -LiteralPath $native
try {
    & "$vc\bin\Hostx64\x64\cl.exe" /nologo /std:c++20 /utf-8 /O2 /MT /EHsc /W4 /DUNICODE /D_UNICODE /D_WIN32_WINNT=0x0A00 "/I$vc\include" "/I$kit\Include\$sdk\ucrt" "/I$kit\Include\$sdk\um" "/I$kit\Include\$sdk\shared" MfSignalProbe.cpp /link "/LIBPATH:$vc\lib\x64" "/LIBPATH:$kit\Lib\$sdk\um\x64" "/LIBPATH:$kit\Lib\$sdk\ucrt\x64" advapi32.lib tdh.lib ole32.lib
    if ($LASTEXITCODE -ne 0) {throw 'Probe build failed'}
    & "$vc\bin\Hostx64\x64\cl.exe" /nologo /std:c++20 /utf-8 /O2 /MT /EHsc /W4 /DUNICODE /D_UNICODE /D_WIN32_WINNT=0x0A00 "/I$vc\include" "/I$kit\Include\$sdk\ucrt" "/I$kit\Include\$sdk\um" "/I$kit\Include\$sdk\shared" "/I$kit\Include\$sdk\winrt" "/I$kit\Include\$sdk\cppwinrt" /bigobj HdrWindowProbe.cpp /link "/LIBPATH:$vc\lib\x64" "/LIBPATH:$kit\Lib\$sdk\um\x64" "/LIBPATH:$kit\Lib\$sdk\ucrt\x64" d3d11.lib windowsapp.lib user32.lib ole32.lib
    if ($LASTEXITCODE -ne 0) {throw 'Capture build failed'}
} finally { Pop-Location }
