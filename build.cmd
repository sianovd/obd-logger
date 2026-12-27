@echo off
rem Tests, then builds the phone, the car radio and the Windows version into dist. Stops at the first error.
setlocal
cd /d "%~dp0"
set DOTNET=E:\Android\dotnet\dotnet.exe
set OUT=src\App\bin\Release\net10.0-android\cz.osobni.daciaobd-Signed.apk
set COMMON=build src/App -c Release -p:AndroidSdkDirectory=E:/Android/sdk -p:JavaSdkDirectory=E:/Android/jdk -p:AndroidKeyStore=True -p:AndroidSigningKeyStore=E:/Android/dacia-obd.keystore -p:AndroidSigningKeyAlias=androiddebugkey -p:AndroidSigningStorePass=android -p:AndroidSigningKeyPass=android

if not exist dist mkdir dist
%DOTNET% test tests || goto failed
%DOTNET% %COMMON% || goto failed
copy /y "%OUT%" dist\ObdLogger.apk || goto failed
%DOTNET% %COMMON% -p:ForRadio=true || goto failed
copy /y "%OUT%" dist\ObdLogger-radio.apk || goto failed
rem The runtime of this version is already in the package cache, so nothing is downloaded.
dotnet publish src/Desktop -c Release -o dist -p:RuntimeFrameworkVersion=10.0.9 || goto failed
echo.
echo DONE: dist\ObdLogger.apk, dist\ObdLogger-radio.apk and dist\ObdLogger.exe
pause
exit /b 0

:failed
echo.
echo FAILED. Send the output above this line.
pause
exit /b 1
