Option Explicit

Dim fso, shell, scriptDir, powerShell, command, exitCode
Set fso = CreateObject("Scripting.FileSystemObject")
Set shell = CreateObject("WScript.Shell")

' Guard: silently exit with NO spinning wheel if T3 Code is not installed on this PC.
Function IsT3Installed()
    Dim localApp, userProf, t3Home, progDir, folder, f
    localApp = shell.ExpandEnvironmentStrings("%LOCALAPPDATA%")
    userProf = shell.ExpandEnvironmentStrings("%USERPROFILE%")
    t3Home = shell.ExpandEnvironmentStrings("%T3CODE_HOME%")
    If t3Home <> "" And t3Home <> "%T3CODE_HOME%" Then
        If fso.FileExists(fso.BuildPath(fso.BuildPath(t3Home, "userdata"), "statev2.sqlite")) Then
            IsT3Installed = True
            Exit Function
        End If
    End If
    If fso.FileExists(fso.BuildPath(fso.BuildPath(fso.BuildPath(userProf, ".t3"), "userdata"), "statev2.sqlite")) Then
        IsT3Installed = True
        Exit Function
    End If
    progDir = fso.BuildPath(fso.BuildPath(localApp, "Programs"), "t3code")
    If fso.FolderExists(progDir) Then
        Set folder = fso.GetFolder(progDir)
        For Each f In folder.Files
            If LCase(fso.GetExtensionName(f.Name)) = "exe" Then
                IsT3Installed = True
                Exit Function
            End If
        Next
    End If
    IsT3Installed = False
End Function

If Not IsT3Installed() Then
    WScript.Quit 0
End If

scriptDir = fso.GetParentFolderName(WScript.ScriptFullName)
powerShell = shell.ExpandEnvironmentStrings("%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe")
command = """" & powerShell & """ -NoProfile -ExecutionPolicy RemoteSigned -File """ & _
          fso.BuildPath(scriptDir, "t3-sync.ps1") & """ -Launch"

' The optional ring watches this pipe. Its absence or failure must never block sync.
Dim ring
Set ring = Nothing
On Error Resume Next
Set ring = shell.Exec("""" & fso.BuildPath(scriptDir, "t3-sync-ring.exe") & """")
On Error GoTo 0

exitCode = shell.Run(command, 0, True)

On Error Resume Next
If Not (ring Is Nothing) Then
    If exitCode = 0 Then ring.StdIn.Write "1"
    ring.StdIn.Close
End If
On Error GoTo 0

If exitCode <> 0 Then
    MsgBox "T3 Code sync could not finish. See " & _
        shell.ExpandEnvironmentStrings("%LOCALAPPDATA%\Windhawk\T3ChatSync\sync_t3.log"), _
        vbExclamation, "T3 Code sync"
End If
