# MarketData Worker Windows Deployment

## Publish

```powershell
powershell -ExecutionPolicy Bypass -File tools\deploy\publish-worker.ps1
```

The command publishes `publish\worker`, including the service scripts.

## Configure

Edit `publish\worker\appsettings.json` for non-secret settings such as:

- DuckDB, Parquet archive, and health paths.
- MD shard count.
- instrument list.
- queue, batch, archive, and retry settings.

Set CTP secrets at the Windows Service account/process level:

```text
SIMNOW_BROKER_ID
SIMNOW_USER_ID
SIMNOW_PASSWORD
SIMNOW_MD_FRONT
SIMNOW_TD_FRONT
SIMNOW_APP_ID
SIMNOW_AUTH_CODE
```

Do not put CTP credentials in `appsettings.json` or this repository.

## Install

Run PowerShell as Administrator from the published directory:

```powershell
.\install-service.ps1
Start-Service MarketDataWorker
Get-Content .\health\worker.json
```

## Stop and uninstall

```powershell
Stop-Service MarketDataWorker
.\uninstall-service.ps1
```

The Worker drains Raw and minute-bar queues before closing DuckDB.
