$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcDir = Join-Path $root 'src'
$outExe = Join-Path $root '目录联接助手.exe'

$netDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $netDir 'csc.exe'
$wpfDir = Join-Path $netDir 'WPF'

if (-not (Test-Path $csc)) {
    throw "未找到 .NET Framework 4.x 编译器: $csc"
}

$sources = @(
    (Join-Path $srcDir 'AssemblyInfo.cs'),
    (Join-Path $srcDir 'Models.cs'),
    (Join-Path $srcDir 'ReparseHelper.cs'),
    (Join-Path $srcDir 'SafetyAnalyzer.cs'),
    (Join-Path $srcDir 'JunctionEngine.cs'),
    (Join-Path $srcDir 'ShellHelper.cs'),
    (Join-Path $srcDir 'MainWindow.cs'),
    (Join-Path $srcDir 'Program.cs')
)

$manifest = Join-Path $srcDir 'app.manifest'
$iconFile = Join-Path $srcDir 'app.ico'

$refs = @(
    "$wpfDir\PresentationCore.dll",
    "$wpfDir\PresentationFramework.dll",
    "$wpfDir\WindowsBase.dll",
    "$netDir\System.Xaml.dll",
    "$netDir\System.Windows.Forms.dll",
    "$netDir\System.Web.Extensions.dll",
    "$netDir\System.ServiceProcess.dll",
    "$netDir\System.Drawing.dll"
)

$argsList = @(
    '/nologo',
    '/target:winexe',
    '/platform:anycpu',
    '/optimize+',
    '/codepage:65001',
    '/utf8output',
    "/win32manifest:$manifest",
    "/out:$outExe"
)
if (Test-Path -LiteralPath $iconFile) {
    $argsList += "/win32icon:$iconFile"
    $argsList += "/resource:$iconFile,JunctionHelper.app.ico"
}
foreach ($r in $refs) {
    $argsList += "/r:$r"
}
$argsList += $sources

Write-Host "正在编译 目录联接助手.exe ..." -ForegroundColor Cyan
& $csc @argsList
if ($LASTEXITCODE -ne 0) {
    throw "编译失败，退出码: $LASTEXITCODE"
}

$fi = Get-Item -LiteralPath $outExe
Write-Host ("编译成功: {0} ({1:N1} KB)" -f $fi.FullName, ($fi.Length / 1KB)) -ForegroundColor Green
