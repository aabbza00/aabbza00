# VPS acceptance record — 14 December 2026 (Asia/Bangkok)

## Observed installation

- Windows Server 2025 Standard Evaluation desktop; the desktop displayed a 180-day evaluation license. Permanent licensing remains a provider follow-up.
- Installed RAM: 4 GB. C: capacity: 47.0 GB, with approximately 29 GB free before the first tick download. CPU core allocation has not been verified.
- PowerShell 7.6.6 installed from the official Microsoft release. cTrader Desktop 5.10.37 installed from the official Spotware download.
- The combined artifact from [CI run 49219786425](https://github.com/aabbza00/aabbza00/actions/runs/49219786425), source commit `92b1c0f8a32a868dec7bf63f3663ac26dcfb3114`, was extracted to `C:\XauDemo`. The expected `package`, `ops`, `docs`, and `evidence` directories were visible. No remote SHA-256 comparison has yet been executed.
- `package\cli\XauDemoBot.algo` was imported successfully. A local instance was selected under a trading account visibly marked **Demo**. No real-time bot Start button was used.

## First native GUI run

| Setting | Observed value |
| --- | --- |
| Algorithm | XauDemoBot from the artifact above |
| Instrument / period | XAUUSD / m15 |
| Data | Server tick data |
| Initial simulated balance | USD 500 |
| Commission | USD 30 per USD 1 million volume |
| Start date | 01/11/2026 |
| End date | 01/12/2026 |
| Backtest Only | true |
| Trade risk / daily loss / peak DD | 0.5% / 2% / 10% |

The first download progressed from 0% to 82%, then the GUI returned to an enabled Backtesting start control with the simulation clock at **01/12/2026 23:59:59**, simulated balance/equity USD 500, net USD 0, and an empty trade-history table. Thus the GUI end-date selector includes that calendar day; do not call it identical to the queue's CLI midnight end boundary without checking CLI semantics.

This is an initial observed run, **not yet an accepted smoke test**. The startup/log entries have not yet been inspected and the native report has not yet been exported. Zero trades do not establish either profitability or correct strategy execution. Check for `START`, `BLOCKED`, exceptions, warmup, and risk/sizing skips before deciding whether to extend the sample or change diagnostics. Do not loosen risk limits to force trades.

## Remaining acceptance gates

- Inspect and preserve the native GUI log and exported report.
- Run the installed Windows CLI version/help and metadata checks. The executable is present in the Spotware installation, but it has not yet been executed through a remote shell.
- Create the private local config, verify the matching algorithm hash, initialize the owner-bound DPAPI credential, and verify the exact Demo account.
- Run the first fixed queue job through the real CLI; check its HTML/JSON/log evidence and account/period/settings.
- Install Task Scheduler under the same Windows owner, test a scheduled invocation, and verify behavior after a reboot/disconnected session.
- Recheck disk/cache usage before the longer historical jobs.

No real scheduled task, private config, or encrypted CLI credential has been created during this deployment session. No unattended CLI run, Demo forward run, or Live run is claimed. The 67 C# tests and 32 Windows fixture tests in CI establish their documented safety/integration coverage, not market performance or remote deployment acceptance.

Account identifiers, IP addresses, credentials, and unredacted account screenshots are intentionally excluded from this public record.
