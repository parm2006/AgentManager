$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
$type=[Reflection.Assembly]::LoadFile("$PSScriptRoot\Relay.exe").GetType('Notch')
$flags=[Reflection.BindingFlags]'NonPublic,Instance'
$args2=[object[]]::new(1)
$args2[0]=[string[]]@('--demo')
$w=$type.GetConstructors($flags)[0].Invoke($args2)
function Read-Field($name){$type.GetField($name,$flags).GetValue($w)}
function Send-Rows([string]$data){$type.GetMethod('ApplyRows',$flags).Invoke($w,@($data))}
function Move-Pointer([bool]$near){$type.GetMethod('Proximity',$flags).Invoke($w,@($near,[datetime]::UtcNow.AddSeconds($(if($near){0}else{12}))))}
function Check-Mode($expected,$h){
 if((Read-Field mode).ToString() -ne $expected -or (Read-Field targetHeight) -ne $h){throw "Expected $expected $h, got $(Read-Field mode) $(Read-Field targetHeight)"}
}
$head=Read-Field head
function Head-Text{($head.Inlines | ForEach-Object { $_.Text }) -join ''}
$box=Read-Field box
$list=Read-Field list
Send-Rows "unknown`tCodex`tChatGPT`t0`tapp detected`tprocess:12`t"
Move-Pointer $true
Check-Mode List 76
if($list.Children[0].Child.Children[2].Children[0].Text -ne "No chats active"){throw "Empty hover failed"}
if($list.Children[0].Child.Children[0].Child.Text -ne 'Pair an app'){throw 'Missing pairing action'}
$type.GetMethod('LoadConnections',$flags).Invoke($w,@(("Claude"+[char]9+"Interactive"+[char]10+"T3"+[char]9+"Read only"+[char]10+"Cursor"+[char]9+"Configured"+[char]10+"VSCode"+[char]9+"Configured")))
$type.GetMethod('ToggleSettings',$flags).Invoke($w,$null)
Check-Mode List 286
$type.GetMethod('ToggleSettings',$flags).Invoke($w,$null)
if($list.Children[0].Child.Children[0].Child.Text -ne 'Connections'){throw 'Missing connections button'}
Move-Pointer $false
Check-Mode Idle 26
if((Head-Text) -ne "" -or $w.ShowInTaskbar -or $box.Background.ToString() -ne '#FF000000'){throw 'Idle style'}
$type.GetMethod('Refresh',$flags).Invoke($w,$null)
# Zero-banner Alert mode: 0 top bar + 10 padding + 2*58 = 126
Check-Mode Alert 126
if($list.Children.Count -ne 2){throw 'Expected 2 unseen alerts'}
if((Read-Field headBar).Visibility -ne [Windows.Visibility]::Collapsed){throw 'Expected no alert top banner'}
$type.GetMethod('Browse',$flags).Invoke($w,$null)
# No top "4 chats" header in List mode! Height = 0 + 26(foot) + 10 + 4*58 = 268
Check-Mode List 268
if($list.Children.Count -ne 4){throw 'Expected full list of 4 demo rows'}
if((Read-Field headBar).Visibility -ne [Windows.Visibility]::Collapsed){throw 'Expected no chat count header while hovering'}
# Verify all 4 action pills have identical fixed width (68px) and expected labels
$labels=@()
foreach($outer in $list.Children){
 $dock=$outer.Child.Child
 $btn=$dock.Children[0]
 if($btn.Width -ne 68){throw "Expected fixed pill width 68, got $($btn.Width)"}
 $labels+=$btn.Child.Text
}
if(($labels -join ',') -ne 'Reply,Review,Open chat,Open chat'){throw "Unexpected labels: $($labels -join ',')"}
if($env:RELAY_TEST_RENDER){
 $box.BeginAnimation([Windows.FrameworkElement]::WidthProperty,$null)
 $box.BeginAnimation([Windows.FrameworkElement]::HeightProperty,$null)
 $box.Width=502;$box.Height=268
 $blobs=Read-Field blobLayer
 $blobs.BeginAnimation([Windows.UIElement]::OpacityProperty,$null);$blobs.Opacity=0.52
 $footBar=Read-Field footBar
 $footBar.BeginAnimation([Windows.UIElement]::OpacityProperty,$null);$footBar.Opacity=1
 $view=Read-Field scroll
 $view.BeginAnimation([Windows.UIElement]::OpacityProperty,$null);$view.Opacity=1
 $head.BeginAnimation([Windows.UIElement]::OpacityProperty,$null);$head.Opacity=0
 # Simulate hover on row 4's green dot so preview demonstrates the crisp red X!
 $row4DotGrid=$list.Children[3].Child.Child.Children[1]
 $row4DotGrid.Children[0].Opacity=0
 $row4DotGrid.Children[1].Opacity=1
 $box.Measure([Windows.Size]::new(502,268));$box.Arrange([Windows.Rect]::new(0,0,502,268));$box.UpdateLayout()
 $bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new(1004,536,192,192,[Windows.Media.PixelFormats]::Pbgra32)
 $bmp.Render($box)
 $enc=[Windows.Media.Imaging.PngBitmapEncoder]::new()
 $enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
 $file=[io.file]::Create($env:RELAY_TEST_RENDER)
 try{$enc.Save($file)}finally{$file.Dispose()}
}
# Test red-X HideChat and automatic reactivation on newer timestamp!
$rowsList=Read-Field rows
$hideArg=[object[]]::new(1);$hideArg[0]=$rowsList[3]
$type.GetMethod('HideChat',$flags).Invoke($w,$hideArg)
if((Read-Field rows).Count -ne 3){throw "Expected 3 rows after hiding chat 4, got $((Read-Field rows).Count)"}
# Re-sending same timestamp keeps chat 4 hidden
Send-Rows (Read-Field lastRaw)
if((Read-Field rows).Count -ne 3){throw 'Hidden chat should stay hidden when timestamp unchanged'}
# Sending newer timestamp (2000 > 1000) reactivates chat 4!
Send-Rows ((Read-Field lastRaw) -replace "`t1000`t","`t2000`t")
if((Read-Field rows).Count -ne 4){throw 'Hidden chat should reactivate on newer activity'}

# Glance-and-dismiss: after Browse/hover, moving pointer away collapses cleanly to Idle showing counts!
Move-Pointer $false
Check-Mode Idle 26
if((Head-Text) -notlike '4 chats*2 to review'){throw "Expected idle count with reviews, got: $(Head-Text)"}
# Hovering back shows all 4 chats with waiting alerts sorted at the very top
Move-Pointer $true
Check-Mode List 268
if($list.Children[0].Child.Child.Children[0].Child.Text -ne 'Reply'){throw 'Expected waiting alert at top'}
Move-Pointer $false
Check-Mode Idle 26
# Brand-new alert arrives while the first 2 are already glanced -> auto-pops into Alert mode with ONLY the 1 new unseen alert (0 top bar: 10 + 58 = 68)!
Send-Rows "waiting`tClaude`tConduit`t0`tDemo question`t1`t`tWhich monitor should receive the file?`t`t`t`t`t`t1000`tanswer`nwaiting`tCodex`tMeZO`t0`t32% context used`t2`t`tAllow npm test?`t`t`t`t`t`t1000`tpermission`nwaiting`tCursor`tPortfolio`t0`tlog`t5`t`tNew question`t`t`t`t`t`t2000`tanswer`nrunning`tT3`tTest`t0`t18% context`t3`t`t`t`t`t`t`t`t2000"
Check-Mode Alert 68
if($list.Children.Count -ne 1 -or (Head-Text) -notlike '4 chats*3 to review'){throw "Expected 1 new unseen alert, got count=$($list.Children.Count) head=$(Head-Text)"}
# Hover onto the 1 new alert -> Portfolio stays pinned at Row 0 (ZERO vertical shift!) while other chats expand below!
Move-Pointer $true
Check-Mode List 268
if($list.Children[0].Child.Child.Children[2].Children[0].Children[0].Text -ne 'Portfolio'){throw "Expected popped alert Portfolio pinned at row 0 to prevent cursor jump!"}
Move-Pointer $false
Check-Mode Idle 26
Send-Rows ''
if((Head-Text) -ne ''){throw 'Idle counts still visible'}
Check-Mode Idle 26
'Passed idle, blobs, no hover header, red-X dismiss & reactivate, uniform 68px pills, glance-and-dismiss, and new-alert re-pop.'
$helper=[Windows.Interop.WindowInteropHelper]::new($w)
$handle=$helper.EnsureHandle()
$style=$type.GetMethod('GetWindowLong',[Reflection.BindingFlags]'NonPublic,Static').Invoke($null,@($handle,[int]-20))
if(($style -band 0x08040080) -ne 0x08000080){throw "Wrong overlay style $style"}
'Verified actual HWND tool window, no activation and no app-window flag.'
if(Test-Path "$PSScriptRoot\..\work\relay-test-style.ini"){
 $type.GetField('settingsFile',$flags).SetValue($w,"$PSScriptRoot\..\work\relay-test-style.ini")
 $type.GetMethod('ReadSettings',$flags).Invoke($w,$null)
 Check-Mode Idle 32
 if($w.Width -ne 602 -or (Read-Field rowHeight) -ne 72){throw 'Reload failed'}
 'Passed Studio settings reload.'
}
$w.Close()
