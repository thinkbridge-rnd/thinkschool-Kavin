# Stops whatever process listens on the profiling port (5099). Only touches that port.
param([int]$Port = 5099)
Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | ForEach-Object { Stop-Process -Id $_.OwningProcess -Force }
