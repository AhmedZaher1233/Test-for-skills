@echo off
rem Double-click to start EROS on http://localhost:5173
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0run.ps1" %*
