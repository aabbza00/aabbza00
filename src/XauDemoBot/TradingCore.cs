using System;
using System.Globalization;

namespace XauDemo
{
    public static class Numbers
    {
        public static bool Finite(double x) => !double.IsNaN(x) && !double.IsInfinity(x);
        public static bool Positive(double x) => Finite(x) && x > 0;
    }

    public sealed class RiskSettings
    {
        public double TradePercent = 0.5;
        public double DailyPercent = 2;
        public double DrawdownPercent = 10;
        public double BufferPercent = 0.1;

        public bool Valid => Numbers.Positive(TradePercent) && TradePercent <= 0.5 &&
            Numbers.Positive(DailyPercent) && DailyPercent <= 2 &&
            Numbers.Positive(DrawdownPercent) && DrawdownPercent <= 10 &&
            Numbers.Positive(BufferPercent) && BufferPercent < DailyPercent && BufferPercent < DrawdownPercent;
    }

    // Equity includes floating P/L. Days are defined by UTC+7, with no DST.
    // A new day's reference is the first equity observation, not reconstructed midnight equity.
    public sealed class RiskState
    {
        public DateTime Day { get; private set; }
        public double DayStartEquity { get; private set; }
        public double PeakEquity { get; private set; }
        public bool DailyHalted { get; private set; }
        public bool PermanentlyHalted { get; private set; }
        public long LastAttemptBarTicks { get; set; }

        public RiskState(DateTime utc, double equity)
        {
            if (!Numbers.Positive(equity)) throw new ArgumentOutOfRangeException(nameof(equity));
            Day = utc.AddHours(7).Date;
            DayStartEquity = PeakEquity = equity;
        }

        public void Halt() => PermanentlyHalted = true;

        public void Observe(DateTime utc, double equity, RiskSettings settings)
        {
            if (!settings.Valid || !Numbers.Positive(equity)) { Halt(); return; }
            var day = utc.AddHours(7).Date;
            if (day < Day) { Halt(); return; }
            // Check yesterday's loss before rolling over. An existing breach must be
            // flattened even if the first next-day quote arrives after an offline gap.
            if (equity <= DayStartEquity * (1 - settings.DailyPercent / 100)) DailyHalted = true;
            if (day > Day && !DailyHalted)
            {
                Day = day;
                DayStartEquity = equity;
            }
            PeakEquity = Math.Max(PeakEquity, equity);
            if (equity <= PeakEquity * (1 - settings.DrawdownPercent / 100)) Halt();
        }

        // Call only once ALL account positions/pending orders are gone. If a close failed
        // overnight, the daily latch cannot disappear while risk is still outstanding.
        public void RollDayWhenFlat(DateTime utc, double equity)
        {
            if (Numbers.Positive(equity) && utc.AddHours(7).Date > Day)
            {
                Day = utc.AddHours(7).Date;
                DayStartEquity = equity;
                PeakEquity = Math.Max(PeakEquity, equity);
                DailyHalted = false;
            }
        }

        public double Budget(double equity, RiskSettings settings)
        {
            if (!settings.Valid || !Numbers.Positive(equity) || DailyHalted || PermanentlyHalted) return 0;
            double reserve = equity * settings.BufferPercent / 100;
            double daily = equity - DayStartEquity * (1 - settings.DailyPercent / 100) - reserve;
            double peak = equity - PeakEquity * (1 - settings.DrawdownPercent / 100) - reserve;
            return Math.Max(0, Math.Min(equity * settings.TradePercent / 100, Math.Min(daily, peak)));
        }

        public string Encode() => string.Join("|", "v1", Day.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            DayStartEquity.ToString("R", CultureInfo.InvariantCulture), PeakEquity.ToString("R", CultureInfo.InvariantCulture),
            DailyHalted ? "1" : "0", PermanentlyHalted ? "1" : "0", LastAttemptBarTicks.ToString(CultureInfo.InvariantCulture));

        public static RiskState Decode(string text, DateTime utc)
        {
            var p = (text ?? "").Split('|');
            DateTime day;
            double start, peak;
            long ticks;
            if (p.Length != 7 || p[0] != "v1" ||
                !DateTime.TryParseExact(p[1], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day) ||
                !double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out start) ||
                !double.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out peak) ||
                !Numbers.Positive(start) || !Numbers.Positive(peak) || peak < start || day > utc.AddHours(7).Date ||
                (p[4] != "0" && p[4] != "1") || (p[5] != "0" && p[5] != "1") ||
                !long.TryParse(p[6], NumberStyles.None, CultureInfo.InvariantCulture, out ticks) || ticks < 0 || ticks > utc.Ticks)
                throw new FormatException("Invalid persisted risk state; do not reset automatically.");
            return new RiskState(utc, start) { Day = day, DayStartEquity = start, PeakEquity = peak,
                DailyHalted = p[4] == "1", PermanentlyHalted = p[5] == "1", LastAttemptBarTicks = ticks };
        }
    }

    public static class PositionSizing
    {
        // PipValue is in deposit currency per unit. Fees are round-trip deposit currency / lot.
        public static double EstimatedRisk(double units, double stopPips, double spreadPips,
            double slippagePips, double pipValue, double feePerLot, double lotSize)
        {
            if (!Numbers.Positive(units) || !Numbers.Positive(stopPips) || !Numbers.Positive(pipValue) ||
                !Numbers.Positive(lotSize) || !Numbers.Finite(spreadPips) || spreadPips < 0 ||
                !Numbers.Finite(slippagePips) || slippagePips < 0 || !Numbers.Finite(feePerLot) || feePerLot < 0)
                return double.NaN;
            return units * ((stopPips + spreadPips + slippagePips) * pipValue + feePerLot / lotSize);
        }

        public static double Size(double budget, double stopPips, double spreadPips, double slippagePips,
            double pipValue, double feePerLot, double lotSize, double minimum, double maximum, double step)
        {
            if (!Numbers.Positive(budget) || !Numbers.Positive(minimum) || !Numbers.Positive(maximum) ||
                !Numbers.Positive(step) || minimum > maximum) return 0;
            var riskPerUnit = EstimatedRisk(1, stopPips, spreadPips, slippagePips, pipValue, feePerLot, lotSize);
            if (!Numbers.Positive(riskPerUnit)) return 0;
            var units = Math.Floor(Math.Min(maximum, budget / riskPerUnit) / step) * step;
            // No epsilon and no rounding up, including for a minimum lot.
            if (!Numbers.Positive(units) || units < minimum || units > maximum || units * riskPerUnit > budget) return 0;
            return units;
        }
    }

    public enum Signal { None, Buy, Sell }

    public sealed class SignalFrame
    {
        public double Close, Low, High, Fast, Slow, PreviousSlow, PreviousLow, PreviousHigh, PreviousFast;
        public double Rsi, K, D, PreviousK, PreviousD, Atr;
    }

    public static class PullbackSignal
    {
        public static Signal Evaluate(SignalFrame s)
        {
            if (s == null) return Signal.None;
            var prices = new[] { s.Close, s.Low, s.High, s.Fast, s.Slow, s.PreviousSlow,
                s.PreviousLow, s.PreviousHigh, s.PreviousFast, s.Atr };
            foreach (var p in prices) if (!Numbers.Positive(p)) return Signal.None;
            var oscillators = new[] { s.Rsi, s.K, s.D, s.PreviousK, s.PreviousD };
            foreach (var x in oscillators) if (!Numbers.Finite(x) || x < 0 || x > 100) return Signal.None;
            if (s.Low > s.Close || s.Close > s.High || s.PreviousLow > s.PreviousHigh) return Signal.None;
            if (s.Close > s.Fast && s.Fast > s.Slow && s.Slow > s.PreviousSlow &&
                s.PreviousLow <= s.PreviousFast && s.PreviousK <= 20 && s.PreviousK <= s.PreviousD &&
                s.K > s.D && s.Rsi >= 50 && s.Rsi <= 70) return Signal.Buy;
            if (s.Close < s.Fast && s.Fast < s.Slow && s.Slow < s.PreviousSlow &&
                s.PreviousHigh >= s.PreviousFast && s.PreviousK >= 80 && s.PreviousK >= s.PreviousD &&
                s.K < s.D && s.Rsi >= 30 && s.Rsi <= 50) return Signal.Sell;
            return Signal.None;
        }
    }
}
