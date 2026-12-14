# V6 research design

This is a new implementation based on the original M15 trend-pullback plan and the risk constraints documented in the previous research report. It is not a source-level migration of the V5 Bollinger/M5 implementation. The prior ZIP could not be downloaded; only its current progress report was read. Prior performance numbers must never be attributed to V6.

## Entry rules

All references are closed candles. Within `OnBarClosed`, `Last(0)` is the just-closed candle and `Last(1)` its predecessor. Require 602 loaded bars, valid finite indicator data, and a bar close no more than two minutes old. The two-minute freshness filter intentionally skips stale session/weekend signals.

| Condition | Buy | Sell |
| --- | --- | --- |
| Trend | Close > EMA50 > EMA200; EMA200 rising | Close < EMA50 < EMA200; EMA200 falling |
| Pullback on preceding candle | Low <= preceding EMA50 | High >= preceding EMA50 |
| Stochastic 9-3-3, SMA smoothing | Previous K <= 20 and K <= D; current K > D | Previous K >= 80 and K >= D; current K < D |
| RSI14 | 50 through 70 inclusive | 30 through 50 inclusive |
| Protection | SL = 1.5 Wilder ATR14; TP = twice SL | Same |

These are predeclared candidate rules, not parameters selected from profitable backtests. No trailing stop, averaging down, grid, martingale, or automatic recovery sizing is implemented. Exits are broker SL/TP or emergency risk closures. Results will differ from prior range/breakout candidates.

## Sizing and safety

The order budget is the minimum of trade risk, remaining daily loss allowance, and remaining peak-drawdown allowance. Deduct 0.1% of current equity from the latter two as a buffer. Size down to the volume step using estimated deposit-currency pip value plus spread, slippage reserve, and configured round-trip fee per lot. Cross-check the resulting risk with `Symbol.AmountRisked`. Never round up to the broker minimum. At small balances this can correctly produce no orders.

Default cost reserves are 10 pips of slippage and 30 deposit-currency units per round-trip lot; they are assumptions to verify against the broker, account currency, gold price, and actual fee schedule. They are not the broker's commission model. Swap, FX conversion drift, market gaps, and extreme execution costs can exceed these reserves. cTrader pip value and risk calculations are estimates. Margin use is limited to 80% of currently free margin per proposed order.

The bot rejects orders when broker minimum SL/TP distances exceed the strategy distances, instead of silently changing the strategy. Both pips and percentage distance types are handled. Spread must be no more than 50 pips and 10% of ATR by default. Pip meaning is broker-specific.

The account-wide equity supplies the loss references, including floating P/L. Daily equity is sampled on the first observation of each UTC+7 day; it is not a reconstruction of exact midnight equity while offline. The previous day's breach is checked before rollover. A latched daily breach can reset on a later Thai day only after **all** account positions and pending orders are gone. A peak-drawdown or fault halt never resets automatically.

Only positions/orders with the bot's fixed label and exact symbol are closed/cancelled. Manual and other bots' exposure blocks entries but is never forcibly closed. An inherited bot position with missing risk state causes an emergency halt and flattening, rather than resetting the baseline around it.

## Persistence and execution boundaries

For Demo forward mode, the state key includes broker, account number, and symbol, in cTrader Type-scoped LocalStorage. Peak/day references, daily/permanent latches, and last consumed signal candle are flushed before order submission. A corrupt/unreadable state is retained and entries are disabled. A failed save disables entries and triggers emergency handling. Each backtest/optimization run uses fresh in-memory state, isolated from Demo storage.

Use **one instance on one desktop per Demo account**. LocalStorage is not an atomic distributed lock. Multiple terminals/devices/cloud instances, deleted storage, device migration, account deposits/withdrawals, or manual position changes can invalidate these assumptions. Cloud restart persistence is not validated; use local desktop only. Do not add/remove capital during a test period. Clearing a halt is a manual investigation and new-test decision, not a bot parameter.

After rejected or ambiguous order submission, halt further entries and inspect/close owned positions. Never resubmit that candle, even after restart. Missing protection or filled risk above the authorized budget triggers emergency flattening. Failed closes/cancels keep retrying on ticks and a one-second timer; they do not stop the bot. The timer cannot supply fresh broker prices while disconnected. SL/TP and emergency close fill prices are not guaranteed.

Manual stop preserves ordinary protected positions and saves state; emergency-halted positions get one last close attempt. Once stopped/offline there is no active local retry loop. Investigate rejected closes in cTrader and explicitly manage remaining Demo exposure. An unexpected switch to a Live account stops the bot without any trade mutation, including closing positions.

## Official references

- [Bar event semantics](https://help.ctrader.com/ctrader-algo/how-tos/cbots/handle-bar-events/)
- [Account.IsLive](https://help.ctrader.com/ctrader-algo/references/Account/IAccount/)
- [Symbol sizing, risk and minimum distances](https://help.ctrader.com/ctrader-algo/references/MarketData/Symbols/Symbol/)
- [Local storage](https://help.ctrader.com/ctrader-algo/guides/local-storage/)
- [Spotware cTrader.Automate package](https://www.nuget.org/packages/cTrader.Automate/1.0.21)
