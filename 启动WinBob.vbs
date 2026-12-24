Set WshShell = CreateObject("WScript.Shell")
WshShell.CurrentDirectory = "D:\WinBob"
WshShell.Run """D:\WinBob\node_modules\electron\dist\electron.exe"" .", 0, False
