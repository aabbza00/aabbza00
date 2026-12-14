using System;
using System.Collections.Generic;
using System.Linq;
using cAlgo.API;
using XauDemo;

namespace XauDemo.Tests
{
    public sealed class TestResult
    {
        public string Name { get; set; }
        public bool Passed { get; set; }
        public string Detail { get; set; }
    }
    public sealed class BotProbe : cAlgo.Robots.XauDemoBot
    {
        public void StartBot() => OnStart();
        public void TickBot() => OnTick();
        public void TimerBot() => OnTimer();
        public void BarBot() => OnBarClosed();
        public void StopBot() => OnStop();
        public void ExceptionBot() => OnException(new Exception("test fault"));
    }
    public static class Runner
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);
        private static void Check(bool condition, string message = "Assertion failed")
        { if (!condition) throw new Exception(message); }
        private static void Near(double actual, double expected) => Check(Math.Abs(actual - expected) < 0.0000001, actual + " != " + expected);
        private static SignalFrame Buy() => new SignalFrame {
            Close = 3001, Low = 3000, High = 3002, Fast = 3000, Slow = 2990, PreviousSlow = 2989,
            PreviousLow = 2999, PreviousHigh = 3001, PreviousFast = 3000,
            Rsi = 55, K = 25, D = 20, PreviousK = 15, PreviousD = 18, Atr = 4 };
        private static BotProbe Bot(bool realtime = false, LocalStorage storage = null)
        {
            var b = new BotProbe { BacktestOnly = !realtime, RiskPercent = 0.5, DailyLossPercent = 2,
                MaximumDrawdownPercent = 10, MaxSpreadPips = 50, MaxSpreadAtrRatio = 0.1, SlippagePips = 10, FeePerLot = 30 };
            b.RunningMode = realtime ? RunningMode.RealTime : RunningMode.SilentBacktesting;
            if (storage != null) b.LocalStorage = storage;
            b.Bars.OpenTimes.Latest = Now.AddMinutes(-15);
            b.Bars.ClosePrices.Tail(3001, 3000);
            b.Bars.LowPrices.Tail(3000, 2999);
            b.Bars.HighPrices.Tail(3002, 3001);
            b.Indicators.Fast.Result.Tail(3000, 3000);
            b.Indicators.Slow.Result.Tail(2990, 2989);
            b.Indicators.Rsi.Result.Tail(55, 54);
            b.Indicators.Stoch.PercentK.Tail(25, 15);
            b.Indicators.Stoch.PercentD.Tail(20, 18);
            b.Indicators.Atr.Result.Tail(4, 4);
            return b;
        }
        private static Position Owned() => new Position { Id = 99, Label = cAlgo.Robots.XauDemoBot.OrderLabel,
            SymbolName = "XAUUSD", TradeType = TradeType.Buy, EntryPrice = 3000, VolumeInUnits = 1, StopLoss = 2990, TakeProfit = 3020 };

        public static TestResult[] RunAll()
        {
            var tests = new List<TestResult>();
            Action<string, Action> test = (name, action) => {
                try { action(); tests.Add(new TestResult { Name = name, Passed = true, Detail = "OK" }); }
                catch (Exception ex) { tests.Add(new TestResult { Name = name, Passed = false, Detail = ex.Message }); }
            };
            test("risk: default budget is 0.5%", () => Near(new RiskState(Now, 1000).Budget(1000, new RiskSettings()), 5));
            test("risk: USD500 budget", () => Near(new RiskState(Now, 500).Budget(500, new RiskSettings()), 2.5));
            test("risk: exact daily threshold latches", () => {
                var s = new RiskState(Now, 1000); s.Observe(Now, 980, new RiskSettings());
                Check(s.DailyHalted); Near(s.Budget(1000, new RiskSettings()), 0);
            });
            test("risk: recovery does not clear daily latch", () => {
                var s = new RiskState(Now, 1000); s.Observe(Now, 970, new RiskSettings()); s.Observe(Now, 1000, new RiskSettings()); Check(s.DailyHalted);
            });
            test("risk: peak equity rather than starting balance", () => {
                var s = new RiskState(Now, 1000); s.Observe(Now, 1200, new RiskSettings()); s.Observe(Now, 1080, new RiskSettings()); Check(s.PermanentlyHalted);
            });
            test("risk: permanent halt survives new day", () => {
                var s = new RiskState(Now, 1000); s.Halt(); s.RollDayWhenFlat(Now.AddDays(1), 1000); Check(s.PermanentlyHalted);
            });
            test("risk: Thai midnight starts at 17 UTC", () => {
                var s = new RiskState(new DateTime(2026, 12, 12, 16, 59, 0), 1000);
                s.Observe(new DateTime(2026, 12, 12, 17, 0, 0), 1001, new RiskSettings());
                Check(s.Day == new DateTime(2026, 12, 13)); Near(s.DayStartEquity, 1001);
            });
            test("risk: overnight loss is checked before rollover", () => {
                var s = new RiskState(Now, 1000); s.Observe(Now.AddDays(1), 970, new RiskSettings()); Check(s.DailyHalted && s.Day.Day == 12);
            });
            test("risk: new day resets daily latch only when flat", () => {
                var s = new RiskState(Now, 1000); s.Observe(Now, 970, new RiskSettings()); s.RollDayWhenFlat(Now.AddDays(1), 970); Check(!s.DailyHalted && s.Day.Day == 13);
            });
            test("risk: post-close rollover preserves peak invariant", () => {
                var s = new RiskState(Now, 1000); s.Observe(Now, 970, new RiskSettings());
                s.RollDayWhenFlat(Now.AddDays(1), 1100); Near(s.PeakEquity, 1100);
                Check(RiskState.Decode(s.Encode(), Now.AddDays(1)).Encode() == s.Encode());
            });
            test("risk: boundary buffer reduces budget", () => {
                var s = new RiskState(Now, 1000); s.Observe(Now, 981, new RiskSettings()); Near(s.Budget(981, new RiskSettings()), 0.019);
            });
            test("risk: backward clock halts", () => {
                var s = new RiskState(Now, 1000); s.Observe(Now.AddDays(-1), 1000, new RiskSettings()); Check(s.PermanentlyHalted);
            });
            foreach (double invalid in new[] { double.NaN, double.PositiveInfinity, 0, -1 })
            {
                var value = invalid;
                test("risk: invalid equity " + value, () => { var s = new RiskState(Now, 1000); s.Observe(Now, value, new RiskSettings()); Check(s.PermanentlyHalted); });
            }
            test("risk: settings cannot exceed hard ceilings", () => {
                Check(!new RiskSettings { TradePercent = 0.51 }.Valid);
                Check(!new RiskSettings { DailyPercent = 2.01 }.Valid);
                Check(!new RiskSettings { DrawdownPercent = 10.01 }.Valid);
            });
            test("state: round trip retains peak/latches/attempt", () => {
                var s = new RiskState(Now, 1000); s.Observe(Now, 1100, new RiskSettings()); s.Halt(); s.LastAttemptBarTicks = Now.AddMinutes(-15).Ticks;
                var decoded = RiskState.Decode(s.Encode(), Now); Check(decoded.Encode() == s.Encode());
            });
            test("state: rejects corrupt/future/nonfinite state", () => {
                foreach (var bad in new[] { "", "v1|20261212|NaN|1000|0|0|0", "v1|20261213|1000|1000|0|0|0",
                    "v1|20261212|1000|999|0|0|0", "v1|20261212|1000|1000|yes|0|0", "v1|20261212|1000|1000|0|0|999999999999999999" })
                { bool threw = false; try { RiskState.Decode(bad, Now); } catch (FormatException) { threw = true; } Check(threw, bad); }
            });
            test("sizing: costs and steps included", () => {
                double v = PositionSizing.Size(50, 600, 20, 10, 0.01, 10, 100, 1, 100, 1);
                Near(v, 7); Near(PositionSizing.EstimatedRisk(v, 600, 20, 10, 0.01, 10, 100), 44.8);
            });
            test("sizing: minimum lot is never rounded up", () => Near(PositionSizing.Size(2.5, 600, 20, 10, 0.01, 10, 100, 1, 100, 1), 0));
            test("sizing: invalid inputs rejected", () => {
                Near(PositionSizing.Size(5, 0, 1, 1, 1, 0, 100, 1, 100, 1), 0);
                Near(PositionSizing.Size(5, 2, -1, 1, 1, 0, 100, 1, 100, 1), 0);
                Near(PositionSizing.Size(5, 2, 1, 1, double.NaN, 0, 100, 1, 100, 1), 0);
                Near(PositionSizing.Size(5, 2, 1, 1, 1, 0, 100, 1, 100, 0), 0);
            });
            test("sizing: 5000 seeded risk invariants", () => {
                var random = new Random(73021);
                for (int i = 0; i < 5000; i++)
                {
                    double budget = 0.01 + random.NextDouble() * 1000, sl = 1 + random.NextDouble() * 2000;
                    double spread = random.NextDouble() * 100, fee = random.NextDouble() * 20;
                    double v = PositionSizing.Size(budget, sl, spread, 10, 0.01, fee, 100, 1, 500, 0.1);
                    Check(v == 0 || (v >= 1 && v <= 500 && PositionSizing.EstimatedRisk(v, sl, spread, 10, 0.01, fee, 100) <= budget));
                }
            });
            test("signal: buy pullback", () => Check(PullbackSignal.Evaluate(Buy()) == Signal.Buy));
            test("signal: sell pullback", () => {
                var s = Buy(); s.Close = 2999; s.Low = 2998; s.High = 3000; s.Fast = 3000; s.Slow = 3010; s.PreviousSlow = 3011;
                s.Rsi = 45; s.K = 75; s.D = 80; s.PreviousK = 85; s.PreviousD = 82; Check(PullbackSignal.Evaluate(s) == Signal.Sell);
            });
            test("signal: cross requires an oversold origin", () => { var s = Buy(); s.PreviousK = 21; s.PreviousD = 22; Check(PullbackSignal.Evaluate(s) == Signal.None); });
            test("signal: pullback and trend required", () => { var s = Buy(); s.PreviousLow = 3000.5; Check(PullbackSignal.Evaluate(s) == Signal.None); s = Buy(); s.PreviousSlow = s.Slow; Check(PullbackSignal.Evaluate(s) == Signal.None); });
            test("signal: reject NaN in every field", () => {
                foreach (var field in typeof(SignalFrame).GetFields()) { var s = Buy(); field.SetValue(s, double.NaN); Check(PullbackSignal.Evaluate(s) == Signal.None, field.Name); }
            });
            test("adapter: live guard on every callback", () => {
                var b = Bot(); b.Account.IsLive = true; b.Positions.Add(Owned()); b.StartBot(); b.BarBot(); b.TickBot(); b.TimerBot(); b.ExceptionBot(); b.StopBot();
                Check(b.Stopped && b.Entries == 0 && b.CloseAttempts == 0 && b.CancelAttempts == 0 && b.LocalStorage.Flushes == 0);
            });
            test("adapter: default blocks Demo forward", () => { var b = Bot(); b.RunningMode = RunningMode.RealTime; b.StartBot(); b.BarBot(); Check(b.Stopped && b.Entries == 0); });
            test("adapter: wrong symbol and timeframe blocked", () => {
                var b = Bot(); b.SymbolName = "EURUSD"; b.StartBot(); Check(b.Stopped);
                b = Bot(); b.TimeFrame = TimeFrame.Minute5; b.StartBot(); Check(b.Stopped);
            });
            test("adapter: runtime parameter validation", () => { var b = Bot(); b.RiskPercent = 1; b.StartBot(); Check(b.Stopped && b.Entries == 0); });
            test("adapter: attaches SL and TP 2R", () => {
                var b = Bot(); b.StartBot(); b.BarBot(); Check(b.Entries == 1 && b.Positions.Count == 1);
                var p = b.Positions[0]; Near(p.EntryPrice - p.StopLoss.Value, 6); Near(p.TakeProfit.Value - p.EntryPrice, 12); Near(p.VolumeInUnits, 7);
            });
            test("adapter: uses most recent closed bar", () => { var b = Bot(); b.StartBot(); b.BarBot(); Check(b.Bars.ClosePrices.ReadIndices.SequenceEqual(new[] { 0 }) && b.Indicators.Stoch.PercentK.ReadIndices.SequenceEqual(new[] { 0, 1 })); });
            test("adapter: warmup bars required", () => { var b = Bot(); b.Bars.Count = 601; b.StartBot(); b.BarBot(); Check(b.Entries == 0); });
            test("adapter: stale bars rejected", () => { var b = Bot(); b.Server.TimeInUtc = Now.AddMinutes(3); b.StartBot(); b.BarBot(); Check(b.Entries == 0); });
            test("adapter: no duplicate after position closes", () => { var b = Bot(); b.StartBot(); b.BarBot(); b.Positions.Clear(); b.BarBot(); Check(b.Entries == 1); });
            test("adapter: restart keeps last attempted bar", () => {
                var first = Bot(true); first.StartBot(); first.BarBot(); first.Positions.Clear(); first.StopBot();
                var second = Bot(true, first.LocalStorage); second.StartBot(); second.BarBot(); Check(first.Entries == 1 && second.Entries == 0);
            });
            test("adapter: persisted daily halt survives restart", () => {
                var first = Bot(true); first.StartBot(); first.Account.Equity = 9800; first.TickBot();
                var second = Bot(true, first.LocalStorage); second.StartBot(); second.BarBot(); Check(second.Entries == 0);
            });
            test("adapter: storage flushed before submission", () => { var b = Bot(true); b.StartBot(); b.BarBot(); Check(b.Entries == 1 && b.FlushesAtEntry >= 2); });
            test("adapter: failed persistence blocks entry", () => { var b = Bot(true); b.StartBot(); b.LocalStorage.FailWrite = true; b.BarBot(); Check(b.Entries == 0); });
            test("adapter: corrupt state preserved and blocks entry", () => {
                var storage = new LocalStorage(); storage.Disk["XauDemoV6 Fixture Broker 12345 XAUUSD"] = "corrupt";
                var b = Bot(true, storage); b.StartBot(); b.BarBot(); Check(b.Entries == 0 && storage.Disk.Values.Single() == "corrupt");
            });
            test("adapter: backtests ignore Demo storage", () => {
                var b = Bot(); b.LocalStorage.FailRead = b.LocalStorage.FailWrite = true; b.StartBot(); b.BarBot(); Check(b.Entries == 1 && b.LocalStorage.Flushes == 0);
            });
            test("adapter: account-wide manual exposure blocks entry", () => { var b = Bot(); var p = Owned(); p.Label = "manual"; b.Positions.Add(p); b.StartBot(); b.BarBot(); Check(b.Entries == 0 && b.CloseAttempts == 0); });
            test("adapter: manual pending order blocks entry", () => { var b = Bot(); b.PendingOrders.Add(new PendingOrder { Label = "manual", SymbolName = "EURUSD" }); b.StartBot(); b.BarBot(); Check(b.Entries == 0); });
            test("adapter: high spread blocked", () => { var b = Bot(); b.Symbol.Ask = 3001; b.StartBot(); b.BarBot(); Check(b.Entries == 0); });
            test("adapter: spread ATR ratio blocked", () => { var b = Bot(); b.MaxSpreadAtrRatio = 0.02; b.StartBot(); b.BarBot(); Check(b.Entries == 0); });
            test("adapter: invalid quote blocked", () => { var b = Bot(); b.Symbol.Ask = double.NaN; b.StartBot(); b.BarBot(); Check(b.Entries == 0); });
            test("adapter: USD500 minimum volume blocked", () => { var b = Bot(); b.Account.Equity = 500; b.StartBot(); b.BarBot(); Check(b.Entries == 0); });
            test("adapter: API risk estimate cross-check", () => { var b = Bot(); b.Symbol.RiskFactor = 2; b.StartBot(); b.BarBot(); Check(b.Entries == 0); });
            test("adapter: invalid normalized volume blocked", () => { var b = Bot(); b.Symbol.NormalizationFactor = 2; b.StartBot(); b.BarBot(); Check(b.Entries == 0); });
            test("adapter: margin reserve enforced", () => { var b = Bot(); b.Account.FreeMargin = 50; b.StartBot(); b.BarBot(); Check(b.Entries == 0); });
            test("adapter: broker SL minimum pips", () => { var b = Bot(); b.Symbol.MinStopLossDistance = 1000; b.StartBot(); b.BarBot(); Check(b.Entries == 0); });
            test("adapter: broker minimum percentage interpreted", () => { var b = Bot(); b.Symbol.MinDistanceType = SymbolMinDistanceType.Percentage; b.Symbol.MinStopLossDistance = 1; b.StartBot(); b.BarBot(); Check(b.Entries == 0); });
            test("adapter: missing protection immediately flattened", () => { var b = Bot(); b.OmitStop = true; b.StartBot(); b.BarBot(); Check(b.Entries == 1 && b.CloseAttempts == 1 && b.Positions.Count == 0); });
            test("adapter: excessive filled risk flattened", () => { var b = Bot(); b.FillVolumeFactor = 2; b.StartBot(); b.BarBot(); Check(b.CloseAttempts == 1 && b.Positions.Count == 0); });
            test("adapter: ambiguous null fill is not resubmitted", () => { var b = Bot(); b.NullAfterFill = true; b.StartBot(); b.BarBot(); b.BarBot(); Check(b.Entries == 1 && b.CloseAttempts == 1 && b.Positions.Count == 0); });
            test("adapter: timeout after fill is not resubmitted", () => { var b = Bot(); b.ThrowAfterFill = true; b.StartBot(); b.BarBot(); b.BarBot(); Check(b.Entries == 1 && b.CloseAttempts == 1 && b.Positions.Count == 0); });
            test("adapter: rejection latches halt", () => { var b = Bot(); b.RejectOrder = true; b.StartBot(); b.BarBot(); b.Server.TimeInUtc = Now.AddMinutes(15); b.Bars.OpenTimes.Latest = Now; b.BarBot(); Check(b.Entries == 1); });
            test("adapter: floating loss triggers close", () => { var b = Bot(); b.StartBot(); b.BarBot(); b.Account.Equity = 9799; b.TickBot(); Check(b.CloseAttempts == 1 && b.Positions.Count == 0); });
            test("adapter: failed close retries on timer", () => {
                var b = Bot(); b.StartBot(); b.BarBot(); b.RejectClosesRemaining = 1; b.Account.Equity = 9799;
                b.TickBot(); Check(b.Positions.Count == 1 && !b.Stopped); b.TimerBot(); Check(b.Positions.Count == 0 && b.CloseAttempts == 2);
            });
            test("adapter: overnight failed close retains daily latch", () => {
                var b = Bot(); b.StartBot(); b.BarBot(); b.RejectClosesRemaining = 2; b.Account.Equity = 9799; b.TickBot();
                b.Server.TimeInUtc = Now.AddDays(1); b.TimerBot(); Check(b.Positions.Count == 1 && b.Entries == 1);
                b.TimerBot(); Check(b.Positions.Count == 0 && b.CloseAttempts == 3);
            });
            test("adapter: inherited position without state is flattened", () => { var b = Bot(true); b.Positions.Add(Owned()); b.StartBot(); b.BarBot(); Check(b.Entries == 0 && b.CloseAttempts == 1); });
            test("adapter: halt does not close manual positions", () => {
                var b = Bot(); b.StartBot(); var p = Owned(); p.Label = "manual"; b.Positions.Add(p); b.Account.Equity = 9000; b.TickBot(); Check(b.Positions.Count == 1 && b.CloseAttempts == 0);
            });
            test("adapter: orphan pending cancellation retries", () => {
                var b = Bot(); b.PendingOrders.Add(new PendingOrder { Id = 8, Label = cAlgo.Robots.XauDemoBot.OrderLabel, SymbolName = "XAUUSD" });
                b.RejectCancelsRemaining = 1; b.StartBot(); Check(b.PendingOrders.Count == 1); b.TimerBot(); Check(b.PendingOrders.Count == 0 && b.CancelAttempts == 2);
            });
            test("adapter: unhandled exception flattens and halts", () => { var b = Bot(); b.StartBot(); b.BarBot(); b.ExceptionBot(); b.BarBot(); Check(b.Entries == 1 && b.Positions.Count == 0); });
            test("adapter: switching to Live stops all mutations", () => { var b = Bot(); b.StartBot(); b.BarBot(); b.Account.IsLive = true; b.Account.Equity = 9000; b.TimerBot(); b.ExceptionBot(); b.StopBot(); Check(b.Stopped && b.CloseAttempts == 0 && b.Entries == 1); });
            return tests.ToArray();
        }

        public static int Main()
        {
            var results = RunAll();
            foreach (var r in results) Console.WriteLine((r.Passed ? "PASS " : "FAIL ") + r.Name + ": " + r.Detail);
            Console.WriteLine(results.Count(r => r.Passed) + "/" + results.Length + " passed (offline fixture; no market backtest).");
            return results.All(r => r.Passed) ? 0 : 1;
        }
    }
}
