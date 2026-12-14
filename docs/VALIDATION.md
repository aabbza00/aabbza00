# Validation record — 12 December 2026 (Asia/Bangkok)

## Repository and prior source

The connected GitHub repository was `aabbza00/aabbza00`, public and empty. The workspace initially contained no project files or git checkout. `aabbza00/xau-usd-ctrader` was not accessible through the connector. The current saved V5 progress report was read; it says none of the previous seven strategy/version/timeframe candidates passed the research gate. The source ZIP transfer could not be completed because the local environment could not resolve the download host, so no source-level V5 audit or migration is claimed.

## Local execution completed

The host had .NET runtime 8.0.21 but no .NET SDK and no cTrader API/application found in the checked standard locations. Network DNS also prevented installing the SDK/package. PowerShell 7's bundled C# compiler successfully compiled the **actual production C# source together with an explicit cTrader contract fixture**, and executed 67 tests, including 5,000 seeded sizing cases in one invariant test.

All 67 tests passed. Coverage includes both signal directions; indicator/quote validation; exact daily/peak boundaries; Thai midnight and post-close peak consistency; persistent latches and duplicate protection across restarts; low balance/minimum volume; fee/spread/margin reserves; missing SL/TP; excessive filled risk; null/rejected/timeout submissions; failed close/cancel retries; overnight close failure; corrupted/failed persistence; and Live-account guards across callbacks.

Reproduce with `pwsh -NoProfile -File scripts/Test-Offline.ps1`. The test fixture supplies indicator values and simulates execution; it does not calculate broker indicators, prove actual API signatures, simulate the market, or establish profitability. It cannot establish atomic exclusion across concurrent instances. No tests were marked as native backtests.

## Separate native gate

GitHub Actions is configured to run the same offline suite with .NET 8, then compile the production project against **actual** `cTrader.Automate 1.0.21` with .NET 6 support. Check the specific run and its `native-build.txt` before calling the native build successful. An attempted run, queued run, or offline pass is not a native pass. A successful API compile is still not a cTrader tick backtest or Demo forward result.

The first native CI run **passed**: [run 48988608636](https://github.com/aabbza00/aabbza00/actions/runs/48988608636), source commit `5893dc67fe74a0297ef4edaeb217cefb650be8d9`. Its logs independently confirm 66/66 offline tests, successful production API build, and `.algo` creation. A packaging follow-up explicitly names the output `XauDemoBot.algo`, disables automatic publishing into cTrader folders, and requires source/algo SHA-256 evidence. Check that follow-up run for the final package; the first run predates these packaging settings.

The native generator in this layout emits a directory-derived `src.algo` name. CI requires exactly one generated algorithm, copies its bytes to `package/XauDemoBot.algo`, verifies byte equality with `cmp`, and records both SHA-256 values. This gives the download a stable name without changing the compiled algorithm. The packaging check must pass before using the final download.

There is no new V6 net profit, profit factor, market drawdown, or win rate to report from these local tests. The native GUI deployment run on 14 December is recorded separately in [VPS_ACCEPTANCE.md](VPS_ACCEPTANCE.md): its log and exported report confirm startup/completion with four sizing-budget skips and zero trades. Native fills and real CLI/Task Scheduler acceptance remain outstanding. Follow the Demo runbook for the remaining native market validation.
