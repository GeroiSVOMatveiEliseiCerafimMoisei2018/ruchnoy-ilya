$ErrorActionPreference = "Stop"
$proj = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$fw = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$wpf = "$fw\WPF"
$winmd = "C:\Windows\System32\WinMetadata"
$speechDll = "C:\Windows\Microsoft.NET\assembly\GAC_MSIL\System.Speech\v4.0_4.0.0.0__31bf3856ad364e35\System.Speech.dll"
$outExe = Join-Path $proj "Ручной Илья.exe"

& $csc /nologo /target:winexe /optimize+ `
  "/out:$outExe" `
  "/win32icon:$proj\assets\ilya.ico" `
  "/reference:System.dll" `
  "/reference:System.Core.dll" `
  "/reference:System.Drawing.dll" `
  "/reference:System.Web.Extensions.dll" `
  "/reference:System.Windows.Forms.dll" `
  "/reference:System.Xaml.dll" `
  "/reference:$fw\System.Runtime.dll" `
  "/reference:$winmd\Windows.Foundation.winmd" `
  "/reference:$winmd\Windows.Media.winmd" `
  "/reference:$winmd\Windows.Storage.winmd" `
  "/reference:$speechDll" `
  "/reference:$wpf\WindowsBase.dll" `
  "/reference:$wpf\PresentationCore.dll" `
  "/reference:$wpf\PresentationFramework.dll" `
  "/resource:$proj\assets\idle.png,idle.png" `
  "/resource:$proj\assets\talk.png,talk.png" `
  "/resource:$proj\assets\think.png,think.png" `
  "/resource:$proj\assets\walk_c1.png,walk_c1.png" `
  "/resource:$proj\assets\walk_p1.png,walk_p1.png" `
  "/resource:$proj\assets\walk_c2.png,walk_c2.png" `
  "/resource:$proj\assets\walk_p2.png,walk_p2.png" `
  "/resource:$proj\assets\bf_crouch.png,bf_crouch.png" `
  "/resource:$proj\assets\bf_launch.png,bf_launch.png" `
  "/resource:$proj\assets\bf_tuck.png,bf_tuck.png" `
  "/resource:$proj\assets\bf_land.png,bf_land.png" `
  "/resource:$proj\assets\pk_sprint.png,pk_sprint.png" `
  "/resource:$proj\assets\pk_vault.png,pk_vault.png" `
  "/resource:$proj\assets\pk_leap.png,pk_leap.png" `
  "/resource:$proj\assets\pk_land.png,pk_land.png" `
  "/resource:$proj\assets\handshake.png,handshake.png" `
  "/resource:$proj\assets\ilya.ico,ilya.ico" `
  "/resource:$proj\assets\ilya_ref.wav,ilya_ref.wav" `
  "/resource:$proj\assets\ilya_voice.wav,ilya_voice.wav" `
  "/resource:$proj\assets\phrase_koch.wav,phrase_koch.wav" `
  "/resource:$proj\assets\phrase_golda.wav,phrase_golda.wav" `
  "/resource:$proj\assets\phrase_kruzhok.wav,phrase_kruzhok.wav" `
  "/resource:$proj\assets\phrase_kruzhok2.wav,phrase_kruzhok2.wav" `
  "/resource:$proj\assets\phrase_bratanchik.wav,phrase_bratanchik.wav" `
  "/resource:$proj\assets\clap.wav,clap.wav" `
  "/resource:$proj\assets\fart1.wav,fart1.wav" `
  "/resource:$proj\assets\fart2.wav,fart2.wav" `
  "/resource:$proj\assets\fart3.wav,fart3.wav" `
  "$proj\Program.cs" `
  "$proj\VoiceAgent.cs" `
  "$proj\DesktopPocket.cs"

if ($LASTEXITCODE -ne 0) {
    throw "csc compilation failed with exit code $LASTEXITCODE"
}
Write-Host "Built: $outExe"
