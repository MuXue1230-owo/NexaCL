param(
    [Parameter(Mandatory = $true)][string]$HostExecutable,
    [Parameter(Mandatory = $true)][string]$JavaHome,
    [string]$CompilerJavaHome
)
$ErrorActionPreference = 'Stop'
$hostPath = (Resolve-Path -LiteralPath $HostExecutable).Path
$suffix = if ($IsWindows) { '.exe' } else { '' }
$javaPath = (Resolve-Path -LiteralPath (Join-Path $JavaHome "bin/java$suffix")).Path
if (!$CompilerJavaHome) { $CompilerJavaHome = $JavaHome }
$javacPath = (Resolve-Path -LiteralPath (Join-Path $CompilerJavaHome "bin/javac$suffix")).Path
$release = Get-Content -LiteralPath (Join-Path $JavaHome 'release') -Raw
if ($release -notmatch '(?m)^JAVA_VERSION="(?:1\.)?(\d+)') { throw 'Cannot identify fixture Java major' }
$javaMajor = [int]$Matches[1]
$scratch = Join-Path ([IO.Path]::GetTempPath()) ("nexa-jni-smoke-" + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($scratch) | Out-Null
try {
    & $javacPath -source 8 -target 8 -Xlint:-options -encoding UTF-8 -d $scratch (Join-Path $PSScriptRoot 'fixtures/JvmHostSmoke.java')
    if ($LASTEXITCODE -ne 0) { throw 'javac failed' }
    $cocoaProbe = Join-Path $scratch 'libnexa-cocoa-probe.dylib'
    if ($IsMacOS) {
        & clang -dynamiclib -framework Cocoa -I (Join-Path $CompilerJavaHome 'include') -I (Join-Path $CompilerJavaHome 'include/darwin') -o $cocoaProbe (Join-Path $PSScriptRoot 'fixtures/JvmHostCocoaSmoke.m')
        if ($LASTEXITCODE -ne 0) { throw 'Cocoa probe compilation failed' }
    }
    function Write-Field($writer, [string]$value) {
        $bytes = [Text.Encoding]::UTF8.GetBytes($value)
        $writer.Write([int]$bytes.Length)
        $writer.Write($bytes)
    }
    $modes = @('normal', 'throw', 'exit', 'wait', 'missing-runtime')
    # Test the deployed host's process code page. The PowerShell parent and javac
    # may have a different ANSI code page, so compile before copying to this path.
    if (!$IsWindows -or ([OperatingSystem]::IsWindowsVersionAtLeast(10, 0, 18362) -and
        ($javaMajor -ge 19 -or ($javaMajor -eq 17 -and $release -match '(?m)^JAVA_VERSION="17\.0\.(\d+)' -and [int]$Matches[1] -ge 5)))) {
        $modes += 'unicode'
        if ($IsWindows) { $modes += @('unicode-supplementary', 'unicode-jar') }
    }
    foreach ($scenario in $modes) {
        $supplementaryPath = $scenario -in @('unicode-supplementary', 'unicode-jar')
        $mode = if ($supplementaryPath) { 'unicode' } else { $scenario }
        $working = $scratch
        $classpath = $scratch
        if ($mode -eq 'unicode') {
            $working = Join-Path $scratch '中文 游戏实例'
            $classpath = Join-Path $working $(if ($supplementaryPath) { '依赖 🌏 库' } else { '依赖 库' })
            [IO.Directory]::CreateDirectory($classpath) | Out-Null
            Copy-Item -LiteralPath (Join-Path $scratch 'JvmHostSmoke.class') -Destination $classpath
            if ($scenario -eq 'unicode-jar') {
                $jar = Join-Path $working '游戏 🌏 100% #1.jar'
                [IO.Compression.ZipFile]::CreateFromDirectory($classpath, $jar)
                $classpath = $jar
            }
        }
        $payload = [IO.MemoryStream]::new()
        $writer = [IO.BinaryWriter]::new($payload)
        $writer.Write([int]0x4E4A564D)
        $writer.Write([int]1)
        Write-Field $writer $(if ($mode -eq 'missing-runtime') { Join-Path $scratch 'missing-java' } else { $javaPath })
        Write-Field $writer $working
        Write-Field $writer 'JvmHostSmoke'
        $jvm = @('-Xmx64m', '-Xcheck:jni', '-Dfile.encoding=UTF-8', '-Dnexa.fixture=test value')
        if ($javaMajor -ge 9) { $jvm += @('--add-opens', 'java.base/java.lang=ALL-UNNAMED') }
        if ($IsMacOS) { $jvm += @('-XstartOnFirstThread', '-Xdock:name=Nexa JNI Smoke', "-Dnexa.cocoa.probe=$cocoaProbe") }
        if ($mode -eq 'unicode') { $jvm += @('-Dnexa.name=中文 游戏实例', "-Djava.library.path=$working") }
        $jvm += @('-cp', $classpath)
        $writer.Write([int]$jvm.Length)
        foreach ($value in $jvm) { Write-Field $writer $value }
        $game = @($mode, '', '中文😀')
        if ($mode -eq 'unicode') { $game += @('--username', '小明_玩家', '--gameDir', $working, $classpath) }
        if ($mode -eq 'missing-runtime') { $game = @($mode, '--accessToken', 'private-host-token-fixture') }
        $writer.Write([int]$game.Length)
        foreach ($value in $game) { Write-Field $writer $value }
        $bytes = $payload.ToArray()
        $writer.Dispose()
        $payload.Dispose()
        $start = [Diagnostics.ProcessStartInfo]::new($hostPath)
        $start.ArgumentList.Add('--jvm-host')
        if ($supplementaryPath) {
            $lease = [IO.Directory]::CreateDirectory((Join-Path $scratch ('nexa-classpath-' + [Guid]::NewGuid().ToString('N'))))
            $start.Environment['NEXA_JVM_CLASSPATH_PREFIX'] = Join-Path $lease.FullName ([Guid]::NewGuid().ToString('N'))
        }
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardInput = $true
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        $child = [Diagnostics.Process]::Start($start)
        try {
            $stdout = $child.StandardOutput.ReadToEndAsync()
            $stderr = $child.StandardError.ReadToEndAsync()
            $pipe = [IO.BinaryWriter]::new($child.StandardInput.BaseStream)
            $pipe.Write([int]$bytes.Length)
            $pipe.Write($bytes)
            $pipe.Flush()
            $child.StandardInput.Close()
            if ($mode -eq 'wait') {
                if ($child.WaitForExit(3000)) { throw 'Waiting JVM exited early' }
                $child.Kill($true)
            }
            if (!$child.WaitForExit(15000)) { throw 'JVM host timed out' }
            $output = $stdout.GetAwaiter().GetResult()
            $errorOutput = $stderr.GetAwaiter().GetResult()
            $expectedCode = switch ($mode) { 'normal' { 0 } 'unicode' { 0 } 'throw' { 1 } 'exit' { 7 } 'missing-runtime' { 1 } }
            if ($mode -ne 'wait' -and $child.ExitCode -ne $expectedCode) {
                throw "JVM $mode exit=$($child.ExitCode): $errorOutput"
            }
            if ($mode -eq 'normal' -and ($output -notmatch 'NEXA_JNI_MAIN_RETURNED' -or $output -notmatch 'NEXA_JNI_BACKGROUND_FINISHED' -or $errorOutput -notmatch 'NEXA_JNI_STDERR')) { throw "Missing output: $output $errorOutput" }
            if ($mode -eq 'unicode' -and $output -notmatch 'NEXA_JNI_UNICODE_OK') { throw "Unicode round trip failed: $errorOutput" }
            if ($IsMacOS -and $mode -ne 'missing-runtime' -and $output -notmatch 'NEXA_JNI_COCOA_MAIN_THREAD') { throw "Missing Cocoa first-thread evidence: $errorOutput" }
            if ($mode -eq 'missing-runtime' -and ($errorOutput -notmatch 'JVM library missing' -or $errorOutput -match 'private-host-token-fixture')) { throw 'Missing or unsafe runtime error diagnosis' }
            if ($mode -eq 'throw' -and $errorOutput -notmatch 'NEXA_JNI_EXCEPTION') { throw "Missing exception: $errorOutput" }
            if ($mode -eq 'wait' -and $output -notmatch 'NEXA_JNI_WAITING') { throw "JVM never started: $errorOutput" }
            Write-Output "PASS: JNI host $scenario"
        }
        finally {
            if (!$child.HasExited) { $child.Kill($true); $child.WaitForExit() }
            $child.Dispose()
        }
    }
}
finally {
    $resolved = [IO.Path]::GetFullPath($scratch)
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    if (!$resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -or !(Split-Path $resolved -Leaf).StartsWith('nexa-jni-smoke-')) { throw 'Invalid cleanup path' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
