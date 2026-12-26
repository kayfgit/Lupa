# Uses the settings window and the tray panel the way a person would, and checks what ends up in the settings
# file. Takes over the mouse and keyboard for about half a minute. Positions are for 100% display scaling.
# "Start with Windows" is only tried on CI, since it changes the PC it runs on.
#   tests\windows.ps1 folder\Lupa.exe      (writes folder\Lupa.ini and folder\*.png)
param([Parameter(Mandatory)][string]$Path)
$exe = (Resolve-Path $Path).Path; $folder = Split-Path $exe; $ini = Join-Path $folder 'Lupa.ini'
Add-Type -AssemblyName System.Drawing,System.Windows.Forms
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class T {
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L,T,R,B; }
  [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string c,string t);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h,int m,IntPtr w,IntPtr l);
  [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h,out RECT r);
  [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h,ref RECT p);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr v);
  [DllImport("user32.dll")] public static extern void keybd_event(byte k,byte s,uint f,UIntPtr e);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f,int x,int y,int d,UIntPtr e);
  [StructLayout(LayoutKind.Sequential)] struct ICON { public int cb; public IntPtr hwnd; public int id; public Guid guid; }
  [DllImport("shell32.dll")] static extern int Shell_NotifyIconGetRect(ref ICON i,out RECT r);
  public static RECT TrayIcon(){ RECT r; var i=new ICON{hwnd=Find("LupaMessageWindow"),id=1}; i.cb=Marshal.SizeOf(typeof(ICON)); Shell_NotifyIconGetRect(ref i,out r); return r; }
  [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,System.Text.StringBuilder s,int n);
  public static string InFront(){ var h=GetForegroundWindow(); var s=new System.Text.StringBuilder(99); GetClassName(h,s,99); return h==Panel()?"the panel":h==Find("Lupa settings")?"settings":s+" "+h; }
  public static IntPtr Find(string t){return FindWindow(null,t);}
  // The title alone could be any window that is called Lupa.
  public static IntPtr Panel(){return FindWindow("Window Class","Lupa");}
}
'@
$null=[T]::SetThreadDpiAwarenessContext([IntPtr]::new(-4))
$script:bad=0
function Check($n,$ok,$d=''){ if(-not $ok){$script:bad++}; "  {0}{1}  {2}" -f $(if($ok){'ok    '}else{'FAIL  '}),$n,$d }
function At($x,$y){ $p=New-Object T+RECT; $null=[T]::ClientToScreen($script:w,[ref]$p); $null=[T]::SetCursorPos($p.L+$x,$p.T+$y); Start-Sleep -Milliseconds 80 }
function Click($x,$y){ At $x $y; [T]::mouse_event(2,0,0,0,0); Start-Sleep -Milliseconds 40; [T]::mouse_event(4,0,0,0,0); Start-Sleep -Milliseconds 250 }
function Keys([byte[]]$k){ foreach($x in $k){[T]::keybd_event($x,0,0,0)}; Start-Sleep -Milliseconds 60; [array]::Reverse($k); foreach($x in $k){[T]::keybd_event($x,0,2,0)}; Start-Sleep -Milliseconds 300 }
function Ini($n){ Start-Sleep -Milliseconds 800; $m=Select-String -Path $ini -Pattern "^$n =\s*(.*)$"; if($m){$m.Matches[0].Groups[1].Value}else{"(missing)"} }
function Shot($n){ $r=New-Object T+RECT; $null=[T]::GetClientRect($script:w,[ref]$r); $p=New-Object T+RECT; $null=[T]::ClientToScreen($script:w,[ref]$p); $b=[Drawing.Bitmap]::new($r.R,$r.B+32); $g=[Drawing.Graphics]::FromImage($b); $g.CopyFromScreen($p.L,$p.T-32,0,0,$b.Size); $b.Save("$folder\$n.png"); $g.Dispose(); $b.Dispose() }
"zoom_hotkey = Ctrl+Alt+F23`nsmooth_zoom = false`n" | Set-Content $ini
$p=Start-Process $exe '--startup' -PassThru; Start-Sleep -Milliseconds 1500
$p.Refresh(); "  before opening settings: {0:N1} MB working set, {1:N1} MB commit" -f ($p.WorkingSet64/1MB),($p.PrivateMemorySize64/1MB)
$second=Start-Process $exe -PassThru; $null=$second.WaitForExit(3000)
Check 'a second copy hands over and exits' $second.HasExited
for($i=0;$i -lt 40 -and [T]::Find('Lupa settings') -eq 0;$i++){Start-Sleep -Milliseconds 50}; Start-Sleep -Milliseconds 700
$script:w=[T]::Find('Lupa settings'); Check 'settings open' ($w -ne 0); Check 'settings are in front' ([T]::GetForegroundWindow() -eq $w)
Shot 'ui-open'
Click 320 80; Shot 'ui-recording'
Keys 17,18,0x84; Shot 'ui-recorded'; $v=Ini zoom_hotkey; Check 'new zoom hotkey' ($v -eq 'Ctrl+Alt+F21') $v
Click 320 80; Keys 0x51; Shot 'ui-refused'; $v=Ini zoom_hotkey; Check 'plain Q is refused' ($v -eq 'Ctrl+Alt+F21') $v
Click 320 164; Keys 0x21; $v=Ini zoom_in_hotkey; Check 'zoom in on Page Up' ($v -eq 'PageUp') $v
Click 320 164; Keys 0x08; $v=Ini zoom_in_hotkey; Check 'Backspace removes it' ($v -eq '') $v
Click 320 248; At 320 248; [T]::mouse_event(0x80,0,0,1,0); Start-Sleep -Milliseconds 60; [T]::mouse_event(0x100,0,0,1,0); Start-Sleep -Milliseconds 300; $v=Ini spotlight_hotkey; Check 'spotlight on a mouse button' ($v -eq 'Mouse4') $v
Click 320 248; Keys 0x08
Click 320 80; Keys 0x1B; Check 'Esc only cancels recording' ([T]::Find('Lupa settings') -ne 0)
Click 372 122; $v=Ini hold_to_zoom; Check 'hold mode' ($v -eq 'true') $v
Click 285 122; $v=Ini hold_to_zoom; Check 'press mode' ($v -eq 'false') $v
Click 819 332; $v=Ini smooth_zoom; Check 'switch' ($v -eq 'true') $v
At 671 602; [T]::mouse_event(2,0,0,0,0); foreach($x in 680,700,720,760){At $x 602}; [T]::mouse_event(4,0,0,0,0); $v=Ini spotlight_darkness_percent; Check 'dragging a slider' ([double]$v -gt 85) $v
Keys 0x25; $v2=Ini spotlight_darkness_percent; Check 'arrow key on a slider' ([double]$v2 -eq [double]$v-1) $v2
Shot 'ui-changed'
if($env:CI){
  function Startup { (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run').Lupa }
  Click 387 405; $v=Startup; Check 'Start with Windows on' ($v -eq "`"$exe`" --startup") $v
  Click 387 405; $v=Startup; Check 'Start with Windows off' ($null -eq $v) $v
}
Click 97 614; $v=Ini spotlight_darkness_percent; Check 'reset' ($v -eq '67' -and (Ini zoom_hotkey) -eq 'Alt+Q') $v
$p.Refresh(); "  settings open: {0:N1} MB working set, {1:N1} MB commit" -f ($p.WorkingSet64/1MB),($p.PrivateMemorySize64/1MB)
Keys 0x1B; Start-Sleep -Milliseconds 400; Check 'Esc closes settings' ([T]::Find('Lupa settings') -eq 0)
$null=[T]::PostMessage([T]::Find('LupaMessageWindow'),0x8002,0,0); Start-Sleep -Milliseconds 900; Check 'settings open again' ([T]::Find('Lupa settings') -ne 0)
$null=[T]::PostMessage([T]::Find('Lupa settings'),0x10,0,0); Start-Sleep -Milliseconds 600
$p.Refresh(); Check 'Lupa still runs after closing settings' (-not $p.HasExited); "  settings closed: {0:N1} MB working set, {1:N1} MB commit" -f ($p.WorkingSet64/1MB),($p.PrivateMemorySize64/1MB)
# A real click, because Windows only lets a program come to the front right after one. If the icon is among the
# hidden ones, Windows gives the place of the arrow that shows them; a single left click on the icon does nothing.
function OnIcon { $r=[T]::TrayIcon(); $null=[T]::SetCursorPos(($r.L+$r.R)/2,($r.T+$r.B)/2); Start-Sleep -Milliseconds 200 }
function OpenPanel {
  OnIcon; [T]::mouse_event(2,0,0,0,0); [T]::mouse_event(4,0,0,0,0); Start-Sleep -Milliseconds 800
  OnIcon; [T]::mouse_event(8,0,0,0,0); Start-Sleep -Milliseconds 30; [T]::mouse_event(16,0,0,0,0)
  for($i=0;$i -lt 40 -and [T]::Panel() -eq 0;$i++){Start-Sleep -Milliseconds 50}; Start-Sleep -Milliseconds 600; $script:w=[T]::Panel()
}
OpenPanel; Check 'tray panel opens' ($w -ne 0); Check 'tray panel is in front' ([T]::GetForegroundWindow() -eq $w); Shot 'panel-open'
Click 300 29; Keys 17,18,0x83; Shot 'panel-recorded'; $v=Ini zoom_hotkey; Check 'new zoom hotkey from the tray panel' ($v -eq 'Ctrl+Alt+F20') $v
Click 367 155; $v=Ini spotlight; Check 'switch in the tray panel' ($v -eq 'false') $v
Click 110 328; Start-Sleep -Milliseconds 700; Check 'All settings opens settings and closes the panel' ([T]::Find('Lupa settings') -ne 0 -and [T]::Panel() -eq 0)
foreach($round in 1..3){
  OpenPanel; $opened=[T]::InFront(); $script:w=[T]::Find('Lupa settings'); Click 200 560; Start-Sleep -Milliseconds 400
  $closed=[T]::Panel() -eq 0; Check "clicking elsewhere closes the panel ($round)" $closed "in front: $opened, then $([T]::InFront())"
  if(-not $closed){ $s=[Windows.Forms.Screen]::PrimaryScreen.Bounds; $b=[Drawing.Bitmap]::new($s.Width,$s.Height); [Drawing.Graphics]::FromImage($b).CopyFromScreen($s.Location,[Drawing.Point]::Empty,$s.Size); $b.Save("$folder\panel-stayed-$round.png") }
}
OpenPanel; Click 294 328; Check 'Exit closes Lupa' ($p.WaitForExit(4000)) "exit $($p.ExitCode)"
if(-not $p.HasExited){$p.Kill()}
"$script:bad failed"
exit [int]($script:bad -gt 0)
