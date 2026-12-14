# Build and test on Demo only

## Build

1. Use a local cTrader desktop Demo account and the exact `XAUUSD` symbol on M15. Broker suffixes are deliberately rejected. Verify the account is Demo; the code also rejects `Account.IsLive` unconditionally.
2. With .NET SDK 8 and the .NET 6 targeting pack/SDK available, run the two README commands. The actual bot project references the pinned Spotware package; test doubles are only compiled into the separate test executable.
3. Alternatively create a C# cBot project in cTrader and add **both** production `.cs` files. Do not copy the `tests` folder. Build in cTrader and record its version, build result, source commit/hash, and parameters. A `.dll` compiled against the test fixture is not an installable cBot.
4. Leave `Backtest Only = true`. Building or importing does not authorize or start Demo forward execution. This repository contains no account credentials and no automatic deployment/startup script.

The raw generator's filename can depend on the directory layout. CI packages the single generated `.algo` as `package/XauDemoBot.algo`, compares it byte-for-byte with the raw output, and records both SHA-256 values in its artifact. Use that verified package for a consistently named download.

## Market backtest protocol

Use broker tick data, spread from ticks, actual commissions and swaps. Start independent runs at USD 500 and USD 1,000 to examine minimum-volume feasibility, without increasing the 0.5% risk ceiling. Record broker symbol specification, account currency, pip/lot values, minimum/step volume, min protection distances, date coverage and timezone.

For comparability, inspect 2024-2025 and 2026 through 30 November as separate research periods. Prior research has already viewed those years: **neither is an untouched holdout**. Do not add their independently reset returns into one continuous portfolio. Reserve future data after the frozen V6 commit as prospective evidence, without inspecting/tuning against it first. No such data was tested during this implementation.

Save each native HTML/JSON report, trade history, log, parameters and source SHA-256. Measure net return after costs, profit factor, trade count, maximum equity DD, time active, skipped-signal counts/reasons and last trade date. Flat sections caused by risk halts or minimum volume are not evidence of stable performance. Zero trades do not constitute a pass.

Research gate retained from the prior report: positive net result in both comparison periods, PF >= 1.20, at least 50 trades in each, equity DD < 10%. This gate alone is insufficient to prove an edge; also inspect long inactivity, monthly behavior, execution problems and cost stress. Repeat with wider spreads, increased commission and slippage assumptions. A candidate that fails must remain a failed candidate; do not hide it through repeated tuning or raising risk.

## Demo forward, after native validation

Keep a separate Demo account with one desktop instance, no other bots/manual exposure, stable funding, and persistent local storage. After native build/backtest validation, explicitly choose `Backtest Only = false` to permit Demo forward. Live remains blocked. Start at 0.25% risk if sufficient for the minimum lot; if too small, accept skipped trades rather than forcing volume upward. Risk parameter changes require a documented new test, not a reset of existing loss references.

Monitor daily: fills vs estimates, SL/TP attachment, risk-state persistence/restart, rejected orders/closes, spread/cost assumptions and any inactive periods. Inspect the Demo account manually if the bot halts. Do not clear storage to bypass a loss limit. No Demo forward orders or native backtests were started by this implementation session.
