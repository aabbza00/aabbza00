using System;
using System.Globalization;
using cAlgo.API;
using cAlgo.API.Indicators;
namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class V12EurFeasibility : Robot
    {
        [Parameter("Backtest Only", DefaultValue = true)] public bool BacktestOnly { get; set; }
        [Parameter("Risk Percent", DefaultValue = 0.5)] public double RiskPercent { get; set; }
        [Parameter("Daily Loss", DefaultValue = 2)] public double DailyLossPercent { get; set; }
        [Parameter("Maximum Drawdown", DefaultValue = 10)] public double MaximumDrawdownPercent { get; set; }
        private const double Budget = 2.5;
        private AverageTrueRange _atr;
        private double _pip, _value, _units, _lot;
        private bool _ready;
        private int _samples, _warmup, _stale, _invalid;
        private readonly string[] _names = { "atr1", "atr15", "structure_buy", "structure_sell" };
        private sealed class Row {
            public int N, Pass2, Pass5, Pass10;
            public double StopSum, RiskSum, MinStop = double.PositiveInfinity, MaxStop;
        }
        private readonly Row[] _rows = { new Row(), new Row(), new Row(), new Row() };
        private static bool Positive(double x) => double.IsFinite(x) && x > 0;
        private static double Risk(double stop, double spread, double slip, double value, double fee)
            => (stop + spread + slip) * value + fee;
        protected override void OnStart()
        {
            if (Account.IsLive || RunningMode == RunningMode.RealTime || !BacktestOnly ||
                SymbolName != "EURUSD" || TimeFrame != TimeFrame.Minute5 || Account.Asset.Name != "USD" ||
                Account.Equity != 500 || RiskPercent != 0.5 || DailyLossPercent != 2 || MaximumDrawdownPercent != 10)
            { Print("BLOCKED: V12 configuration."); Stop(); return; }
            _units = Symbol.VolumeInUnitsMin; _lot = Symbol.LotSize; _pip = Symbol.PipSize;
            _value = Symbol.PipValue * _units;
            if (_units != 1000 || _lot != 100000 || Math.Abs(_pip - 0.0001) > 1e-10 ||
                !Positive(_value) || Math.Abs(_value - 0.1) > 0.00001 ||
                Math.Abs(Risk(10,1,2,0.1,0.06) - 1.36) > 1e-9)
            { Print("BLOCKED: contract or risk self-test mismatch."); Stop(); return; }
            _atr = Indicators.AverageTrueRange(14, MovingAverageType.WilderSmoothing);
            _ready = true;
            Print("START: Demo only; mode={0}; currency=USD; equity=500; V12 research only.", RunningMode);
            Print(string.Format(CultureInfo.InvariantCulture,"V12 CONTRACT: minUnits={0}; lot={1}; pip={2}; pipValueMin={3}; budget=2.5",_units,_lot,_pip,_value));
        }
        protected override void OnBarClosed()
        {
            if (!_ready) return;
            if (Bars.Count < 202) { _warmup++; return; }
            var now = Server.TimeInUtc;
            double age = (now - Bars.OpenTimes.Last(0).AddMinutes(5)).TotalSeconds;
            if (age < 0 || age > 60) { _stale++; return; }
            double bid = Symbol.Bid, ask = Symbol.Ask, atr = _atr.Result.Last(0);
            if (!Positive(bid) || !Positive(ask) || ask < bid || !Positive(atr)) { _invalid++; return; }
            double low = double.PositiveInfinity, high = double.NegativeInfinity;
            for (int i = 0; i < 3; i++) {
                double l = Bars.LowPrices.Last(i), h = Bars.HighPrices.Last(i);
                if (!Positive(l) || !Positive(h) || l > h) { _invalid++; return; }
                low = Math.Min(low,l); high = Math.Max(high,h);
            }
            double mid = (bid + ask) / 2, spread = (ask - bid) / _pip;
            // Structural distance beyond three closed bars, with 0.2 ATR buffer and 1 ATR floor.
            double buy = Math.Max(atr, mid - low + 0.2 * atr) / _pip;
            double sell = Math.Max(atr, high - mid + 0.2 * atr) / _pip;
            // Research fee reserve: greater of $6/lot round-trip and $60/million USD notional.
            double fee = Math.Max(6 * _units / _lot, 60 * _units * ask / 1000000);
            _samples++;
            Add(_rows[0], atr / _pip, spread, fee);
            Add(_rows[1], 1.5 * atr / _pip, spread, fee);
            Add(_rows[2], buy, spread, fee);
            Add(_rows[3], sell, spread, fee);
        }
        private void Add(Row r, double stop, double spread, double fee)
        {
            // No rounding up of trade size. Evaluate one minimum contract only.
            double a = Risk(stop,spread,2,_value,fee);
            r.N++; r.StopSum += stop; r.RiskSum += a;
            r.MinStop = Math.Min(r.MinStop,stop); r.MaxStop = Math.Max(r.MaxStop,stop);
            if (a <= Budget) r.Pass2++;
            if (Risk(stop,spread,5,_value,fee) <= Budget) r.Pass5++;
            if (Risk(stop,spread,10,_value,fee) <= Budget) r.Pass10++;
        }
        protected override void OnStop()
        {
            if (!_ready) return;
            Print(string.Format(CultureInfo.InvariantCulture,"V12 SUMMARY: samples={0}; warmup={1}; stale={2}; invalid={3}",_samples,_warmup,_stale,_invalid));
            for (int i=0;i<_rows.Length;i++) {
                var r = _rows[i];
                Print(string.Format(CultureInfo.InvariantCulture,"V12 ROW: model={0}; n={1}; pass2={2}; pass5={3}; pass10={4}; avgStopPips={5:F3}; minStopPips={6:F3}; maxStopPips={7:F3}; avgRisk2={8:F4}",
                    _names[i],r.N,r.Pass2,r.Pass5,r.Pass10,r.N>0?r.StopSum/r.N:0,r.N>0?r.MinStop:0,r.MaxStop,r.N>0?r.RiskSum/r.N:0));
            }
            Print("V12 COMPLETE: no order operations; utc=" + Server.TimeInUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",CultureInfo.InvariantCulture));
        }
    }
}