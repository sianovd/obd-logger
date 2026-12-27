@echo off
rem Tests, then builds the phone, the car radio and the Windows version into dist. Stops at the first error.
setlocal
cd /d "%~dp0"
set DOTNET=E:\Android\dotnet\dotnet.exe
set OUT=src\App\bin\Release\net10.0-android\cz.osobni.daciaobd-Signed.apk
set COMMON=build src/App -c Release -p:AndroidSdkDirectory=E:/Android/sdk -p:JavaSdkDirectory=E:/Android/jdk -p:AndroidKeyStore=True -p:AndroidSigningKeyStore=E:/Android/dacia-obd.keystore -p:AndroidSigningKeyAlias=androiddebugkey -p:AndroidSigningStorePass=android -p:AndroidSigningKeyPass=android

%DOTNET% test tests || goto failed
%DOTNET% %COMMON% || goto failed
copy /y "%OUT%" dist\DaciaZaznam.apk || goto failed
%DOTNET% %COMMON% -p:ForRadio=true || goto failed
copy /y "%OUT%" dist\DaciaZaznam-radio.apk || goto failed
rem The runtime of this version is already in the package cache, so nothing is downloaded.
dotnet publish src/Desktop -c Release -o dist -p:RuntimeFrameworkVersion=10.0.9 || goto failed
echo.
echo HOTOVO: dist\DaciaZaznam.apk, dist\DaciaZaznam-radio.apk a dist\DaciaZaznam.exe
pause
exit /b 0

:failed
echo.
echo NEPOVEDLO SE. Posli vypis nad timhle radkem.
pause
exit /b 1
