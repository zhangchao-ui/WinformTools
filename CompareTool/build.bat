@echo off
rem Builds CompareTool.exe with the C# compiler that ships with .NET Framework 4.x
rem (no Visual Studio required). Output: bin\CompareTool.exe
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist bin mkdir bin
"%CSC%" /nologo /codepage:65001 /target:winexe /optimize+ /out:bin\CompareTool.exe ^
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  Program.cs MainForm.cs ComparePanel.cs DiffEngine.cs JsonPanel.cs JsonFormatter.cs JsonFold.cs PlainRichTextBox.cs
if errorlevel 1 (echo BUILD FAILED & exit /b 1)
echo Built bin\CompareTool.exe
