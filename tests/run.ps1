$ErrorActionPreference='Stop'
Push-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
try {
    New-Item -ItemType Directory -Path 'dist' -Force | Out-Null
    & .\build.cmd DotFloatChat_new.exe
    if ($LASTEXITCODE -ne 0) { throw 'Application build failed' }
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /platform:x64 /codepage:65001 /out:dist\ReceiptTests.exe /r:System.Web.Extensions.dll src\MessageQueueStore.cs src\CompletionReceipts.cs tests\ReceiptTests.cs
    if ($LASTEXITCODE -ne 0) { throw 'Test build failed' }
    & .\dist\ReceiptTests.exe release\DotFloatChat_new.exe dist\injected.js
    if ($LASTEXITCODE -ne 0) { throw 'Queue test failed' }
    if ((Test-Path -LiteralPath 'dist\edge-test\node_modules\playwright-core') -or
        (Test-Path -LiteralPath 'tests\node_modules\playwright-core')) {
        & node .\tests\verify-edge.cjs
        if ($LASTEXITCODE -ne 0) { throw 'Headless Edge checks failed' }
        return
    }
    $edge=Join-Path ${env:ProgramFiles(x86)} 'Microsoft/Edge/Application/msedge.exe'
    $testDir=Join-Path $env:TEMP ('DotMonitorTest-'+[Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $testDir|Out-Null
    $html=[uri]::new((Resolve-Path -LiteralPath 'tests/ReplyMonitor.html').Path).AbsoluteUri
    $flags=@('--headless=new','--disable-gpu','--no-first-run','--no-default-browser-check','--disable-extensions','--disable-background-networking','--disable-sync','--disable-component-update','--disable-default-apps','--disable-features=msEdgeFirstRunExperience','--virtual-time-budget=30000','--dump-dom',('--user-data-dir="'+$testDir+'\profile"'),$html)
    $browser=Start-Process -FilePath $edge -ArgumentList $flags -WindowStyle Hidden -RedirectStandardOutput "$testDir/dom.txt" -RedirectStandardError "$testDir/stderr.txt" -PassThru
    if(-not $browser.WaitForExit(30000)){Stop-Process -Id $browser.Id -Force; throw "Browser test timed out"}
    $dom=Get-Content -Raw -Encoding utf8 -LiteralPath "$testDir/dom.txt"
    Write-Output $testDir
    if($browser.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($dom) -or
       $dom -notmatch '<output id="result">PASS 9</output>' -or $dom -notmatch '<output id="send-result">PASS</output>'){
      Get-Content -Encoding utf8 "$testDir/stderr.txt" -Tail 4
      if($dom){Write-Output ([regex]::Matches($dom,'<output[^>]+>.*?</output>').Value)}
      throw "Edge returned empty or failing output. See README for the Playwright runner."
    }
    Write-Output "Full WebView helper passed in headless Edge."
} finally { Pop-Location }
