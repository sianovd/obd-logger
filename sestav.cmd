@echo off
rem Tests, then builds the phone and the car radio version into dist. Stops at the first error.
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
echo.
echo HOTOVO: dist\DaciaZaznam.apk a dist\DaciaZaznam-radio.apk
pause
exit /b 0

:failed
echo.
echo NEPOVEDLO SE. Posli vypis nad timhle radkem.
pause
exit /b 1
