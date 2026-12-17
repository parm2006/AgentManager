$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
$type=[Reflection.Assembly]::LoadFile("$PSScriptRoot\Relay.exe").GetType('Notch')
$flags=[Reflection.BindingFlags]'NonPublic,Instance'
$args2=[object[]]::new(1)
$args2[0]=[string[]]@()
$w=$type.GetConstructors($flags)[0].Invoke($args2)
$root=Join-Path $env:TEMP ("Relay-Forms-"+[guid]::NewGuid())
$d="$root\AppData\Local\AgentRelay"
New-Item -Type Directory -Path $d -Force | Out-Null
$type.GetField('data',[Reflection.BindingFlags]'Static,NonPublic').SetValue($null,$d)
$type.GetMethod('InitKey',$flags).Invoke($w,$null)
function Start-TestHook($event){
 [io.file]::WriteAllText("$d\state.tsv","")
 $start=[Diagnostics.ProcessStartInfo]::new((Get-Command node.exe).Source,('"'+$PSScriptRoot+'\hook.cjs" Claude --interactive'))
 $start.UseShellExecute=$false;$start.RedirectStandardInput=$true;$start.RedirectStandardOutput=$true;$start.CreateNoWindow=$true
 $start.EnvironmentVariables['USERPROFILE']=$root
 $job=[Diagnostics.Process]::Start($start)
 $job.StandardInput.WriteLine($event);$job.StandardInput.Close()
 return $job
}
function Read-Field($name){$type.GetField($name,$flags).GetValue($w)}
function Read-Request{
 for($i=0;$i -lt 80;$i++){
  $file=Get-ChildItem "$d\requests" -Filter '*.txt' -ErrorAction SilentlyContinue|Select-Object -First 1
  if($file){return $file}
  Start-Sleep -Milliseconds 60
 }
 throw 'No request'
}
$question='{"session_id":"test","cwd":"MeZO","hook_event_name":"PreToolUse","tool_name":"AskUserQuestion","tool_input":{"questions":[{"question":"Which workspace should I use?","options":[{"label":"Current project","recommended":true,"description":"Use the existing folder."},{"label":"New workspace"},{"label":"All projects"}]},{"question":"Which checks should I run?","multiSelect":true,"options":[{"label":"Unit tests"},{"label":"Integration tests"}]},{"question":"What should I call this version?"}]}}'
foreach($kind in 'answer','allow','deny'){
 $event=if($kind -eq 'answer'){$question}else{'{"session_id":"test","cwd":"MeZO","hook_event_name":"PermissionRequest","tool_name":"Bash","tool_input":{"command":"echo simulation"}}'}
 $job=Start-TestHook $event
 try{
 $f=Read-Request
 $id=[string]$f.BaseName;$raw=[io.file]::ReadAllText($f.FullName)
 $row=[string[]]@('waiting','Claude','MeZO','0','event','Claude:test',$id,'Which workspace should I use?','','','',$id,'1','',$kind)
 $arg=[object[]]::new(1);$arg[0]=$row
 $panel=$type.GetMethod('Details',$flags).Invoke($w,$arg)
 if($panel.Children.Count -ne 1){throw 'No inline section'}
 $form=$panel.Children[0].Child
 if($kind -eq 'answer'){
  $checks=@($form.Children | Where-Object {$_ -is [Windows.Controls.Border]})
  if($checks.Count -ne 5 -or $checks[0].Child -isnot [Windows.Controls.RadioButton] -or $checks[3].Child -isnot [Windows.Controls.CheckBox]){throw 'Bad option controls'}
  $checks[0].Child.IsChecked=$true;$checks[3].Child.IsChecked=$true;$checks[4].Child.IsChecked=$true
  $inputBox=$form.Children | Where-Object {$_ -is [Windows.Controls.TextBox]}
  $inputBox.Text='V2'
 }
 $values=[string[]]@('Current project','Unit tests, Integration tests','V2')
 $a=[object[]]::new(4);$a[0]=$id.psobject.BaseObject;$a[1]=$raw+'tampered';$a[2]=$kind.psobject.BaseObject;$a[3]=$values
 if($type.GetMethod('Respond',$flags).Invoke($w,$a)){throw 'Tampered prompt accepted'}
 $a[1]=$raw
 if(!$type.GetMethod('Respond',$flags).Invoke($w,$a)){throw 'Signing failed'}
 if(!$job.WaitForExit(3000)){throw 'No response'}
 $result=($job.StandardOutput.ReadToEnd() | ConvertFrom-Json).hookSpecificOutput
 if($kind -eq 'answer'){
 if($result.updatedInput.answers.'Which checks should I run?' -ne 'Unit tests, Integration tests' -or $result.updatedInput.answers.'What should I call this version?' -ne 'V2'){throw 'Answer mismatch'}
 }elseif($result.decision.behavior -ne $kind){throw 'Permission mismatch'}
 "Verified $kind"
 }finally{if(!$job.HasExited){$job.Kill()}}
}
$w.Close()
