@echo off
start "" "%LOCALAPPDATA%\CodexTokenLedger\runtime\Scripts\pythonw.exe" -B "%~dp0plugins\token-ledger\ledger.py" --open
