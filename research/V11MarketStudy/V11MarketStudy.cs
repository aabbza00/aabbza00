using System;
using System.Collections.Generic;
using System.Globalization;
using cAlgo.API;
using cAlgo.API.Indicators;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC,
           AccessRights = AccessRights.None)]
    public class V11MarketStudy : Robot
    {
        [Parameter("Backtest Only", DefaultValue = true)]
        public bool BacktestOnly { get; set; }

        [Parameter("Risk Percent", DefaultValue = 0.5)]
        public double RiskPercent { get; set; }

        [Parameter("Daily Loss", DefaultValue = 2)]
        public double DailyLossPercent { get; set; }

        [Parameter("Maximum Drawdown", DefaultValue = 10)]
        public double MaximumDrawdownPercent { get; set; }

        private ExponentialMovingAverage _fast, _slow;
        private AverageTrueRange _atr;

        private readonly int[] _horizons = { 15, 30, 60 };
        private readonly List<Observation> _pending =
            new List<Observation>();

        private readonly Stats[,] _stats = new Stats[2, 3];

        private bool _ready;
        private int _samples, _riskPass, _spreadBlocked;
        private int _stale, _missing, _warmup;
        private double _units, _pip, _pipValue, _fee;

        private class Observation
        {
            public DateTime Time;
            public double Bid, Ask;
            public int Side, Next;
            public bool Affordable;
        }

        private class Stats
        {
            public int Count, TrendWins, CounterWins;
            public double TrendNet, CounterNet;
        }

        // Independent 30-minute markouts; baseline V11 remains intact.
        private sealed class StudyObservation
        {
            public DateTime Due;
            public double Bid, Ask, Atr, Spread;
            public int Side, Hour;
            public bool SpreadPass;
        }
        private sealed class StudyStats
        {
            public int N, Pass05, Pass075, Pass15;
            public double Mid, QuoteA, QuoteB;
        }
        private readonly List<StudyObservation> _studyPending = new List<StudyObservation>();
        private readonly SortedDictionary<string, StudyStats> _study = new SortedDictionary<string, StudyStats>(StringComparer.Ordinal);
        private int _studySamples, _studyMissing;

        private void StudyBar(DateTime now, double bid, double ask, double atr,
            double fast, double slow, double close, double spread)
        {
            int side = close > fast && fast > slow ? 1 : close < fast && fast < slow ? -1 : 0;
            _studySamples++;
            _studyPending.Add(new StudyObservation {
                Due = now.AddMinutes(30), Bid = bid, Ask = ask, Atr = atr,
                Spread = spread, Side = side, Hour = now.Hour,
                SpreadPass = spread <= 50 && (ask - bid) / atr <= 0.1
            });
        }

        private void StudyAdd(string key, StudyObservation p, double mid, double a, double b)
        {
            if (!_study.TryGetValue(key, out StudyStats s)) { s = new StudyStats(); _study.Add(key, s); }
            s.N++; s.Mid += mid; s.QuoteA += a; s.QuoteB += b;
            double risk(double multiple) => _units * _pipValue * (multiple * p.Atr / _pip + p.Spread + 10) + _fee;
            if (p.SpreadPass && risk(0.5) <= 2.50) s.Pass05++;
            if (p.SpreadPass && risk(0.75) <= 2.50) s.Pass075++;
            if (p.SpreadPass && risk(1.5) <= 2.50) s.Pass15++;
        }

        private void StudyTick(DateTime now, double bid, double ask)
        {
            for (int i = _studyPending.Count - 1; i >= 0; i--)
            {
                var p = _studyPending[i];
                if (now < p.Due) continue;
                _studyPending.RemoveAt(i);
                if ((now - p.Due).TotalSeconds > 60) { _studyMissing++; continue; }
                double scale = _pipValue * _units / _pip;
                double buy = (bid - p.Ask) * scale;
                double sell = (p.Bid - ask) * scale;
                double mid = ((bid + ask) - (p.Bid + p.Ask)) * 0.5 * scale;
                // A/B: trend/counter for aligned bars; buy/sell for mixed bars.
                double a = p.Side < 0 ? sell : buy;
                double b = p.Side < 0 ? buy : sell;
                if (p.Side < 0) mid = -mid;
                // Eligibility is based solely on information at entry, never the markout.
                if (p.SpreadPass)
                {
                    string regime = p.Side == 0 ? "mixed" : "aligned";
                    double risk05 = _units * _pipValue * (0.5 * p.Atr / _pip + p.Spread + 10) + _fee;
                    double risk075 = _units * _pipValue * (0.75 * p.Atr / _pip + p.Spread + 10) + _fee;
                    double risk15 = _units * _pipValue * (1.5 * p.Atr / _pip + p.Spread + 10) + _fee;
                    if (risk05 <= 2.50) StudyAdd("eligible_05_" + regime, p, mid, a, b);
                    if (risk075 <= 2.50) StudyAdd("eligible_075_" + regime, p, mid, a, b);
                    if (risk15 <= 2.50) StudyAdd("eligible_15_" + regime, p, mid, a, b);
                }
                if (p.Side == 0) { StudyAdd("mixed_buy_sell", p, mid, a, b); continue; }
                StudyAdd("aligned_all", p, mid, a, b);
                StudyAdd(p.Side > 0 ? "direction_up" : "direction_down", p, mid, a, b);
                StudyAdd(p.Hour < 7 ? "utc_00_07" : p.Hour < 13 ? "utc_07_13" : p.Hour < 21 ? "utc_13_21" : "utc_21_24", p, mid, a, b);
                StudyAdd(p.Atr < 2 ? "atr_lt2" : p.Atr < 4 ? "atr_2_4" : "atr_ge4", p, mid, a, b);
                StudyAdd(p.Spread <= 1.5 ? "spread_le1.5" : p.Spread <= 3 ? "spread_1.5_3" : "spread_gt3", p, mid, a, b);
                StudyAdd(p.SpreadPass ? "spread_filter_pass" : "spread_filter_fail", p, mid, a, b);
            }
        }

        private void StudyFinish()
        {
            Print("V11.1 SUMMARY: samples={0}; missing={1}; censored={2}; feePerSample={3}; slip10PerSample={4}",
                _studySamples, _studyMissing, _studyPending.Count, _fee, 10 * _units * _pipValue);
            foreach (var kv in _study)
            {
                var s = kv.Value;
                double a = s.QuoteA / s.N, b = s.QuoteB / s.N;
                double slip = _units * _pipValue;
                Print(string.Format(CultureInfo.InvariantCulture,
                    "V11.1 COHORT: group={0}; n={1}; midA={2:F4}; quoteA={3:F4}; quoteB={4:F4}; net0A={5:F4}; net0B={6:F4}; net5A={7:F4}; net5B={8:F4}; net10A={9:F4}; net10B={10:F4}; pass05={11}; pass075={12}; pass15={13}",
                    kv.Key, s.N, s.Mid / s.N, a, b, a - _fee, b - _fee, a - _fee - 5 * slip, b - _fee - 5 * slip,
                    a - _fee - 10 * slip, b - _fee - 10 * slip, s.Pass05, s.Pass075, s.Pass15));
            }
        }

        private static bool Positive(double x)
        {
            return double.IsFinite(x) && x > 0;
        }

        protected override void OnStart()
        {
            if (Account.IsLive ||
                RunningMode == RunningMode.RealTime ||
                !BacktestOnly ||
                SymbolName != "XAUUSD" ||
                TimeFrame != TimeFrame.Minute15 ||
                Account.Asset.Name != "USD" ||
                Account.Equity != 500 ||
                RiskPercent != 0.5 ||
                DailyLossPercent != 2 ||
                MaximumDrawdownPercent != 10)
            {
                Print("BLOCKED: V11 research configuration.");
                Stop();
                return;
            }

            _units = Symbol.VolumeInUnitsMin;
            _pip = Symbol.PipSize;
            _pipValue = Symbol.PipValue;

            if (!Positive(_units) || !Positive(_pip) ||
                !Positive(_pipValue) ||
                !Positive(Symbol.LotSize))
            {
                Print("BLOCKED: invalid symbol contract.");
                Stop();
                return;
            }

            _fee = 30.0 * _units / Symbol.LotSize;

            _fast = Indicators.ExponentialMovingAverage(
                Bars.ClosePrices, 50);

            _slow = Indicators.ExponentialMovingAverage(
                Bars.ClosePrices, 200);

            _atr = Indicators.AverageTrueRange(
                14, MovingAverageType.WilderSmoothing);

            for (int g = 0; g < 2; g++)
                for (int h = 0; h < 3; h++)
                    _stats[g, h] = new Stats();

            _ready = true;

            Print("START: Demo only; mode={0}; currency=USD; equity=500; V11 research only.",
                RunningMode);
        }

        protected override void OnBarClosed()
        {
            if (!_ready) return;

            if (Bars.Count < 602)
            {
                _warmup++;
                return;
            }

            var now = Server.TimeInUtc;
            var age = now - Bars.OpenTimes.Last(0).AddMinutes(15);

            if (age.TotalSeconds < 0 || age.TotalSeconds > 120)
            {
                _stale++;
                return;
            }

            double bid = Symbol.Bid;
            double ask = Symbol.Ask;
            double atr = _atr.Result.Last(0);
            double fast = _fast.Result.Last(0);
            double slow = _slow.Result.Last(0);
            double close = Bars.ClosePrices.Last(0);

            if (!Positive(bid) || !Positive(ask) ||
                ask < bid || !Positive(atr) ||
                !Positive(fast) || !Positive(slow) ||
                !Positive(close))
                return;

            double spread = (ask - bid) / _pip;
            StudyBar(now, bid, ask, atr, fast, slow, close, spread);

            if (spread > 50 || (ask - bid) / atr > 0.1)
            {
                _spreadBlocked++;
                return;
            }

            int side = 0;

            if (close > fast && fast > slow) side = 1;
            if (close < fast && fast < slow) side = -1;

            if (side == 0) return;

            double plannedRisk =
                _units * _pipValue *
                (1.5 * atr / _pip + spread + 10) + _fee;

            bool affordable = plannedRisk <= 2.50;

            _samples++;

            if (affordable) _riskPass++;

            _pending.Add(new Observation
            {
                Time = now,
                Bid = bid,
                Ask = ask,
                Side = side,
                Affordable = affordable
            });
        }

        protected override void OnTick()
        {
            if (!_ready) return;

            double bid = Symbol.Bid;
            double ask = Symbol.Ask;

            if (!Positive(bid) || !Positive(ask) || ask < bid)
                return;

            var now = Server.TimeInUtc;

            StudyTick(now, bid, ask);

            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var p = _pending[i];

                while (p.Next < _horizons.Length)
                {
                    var due = p.Time.AddMinutes(
                        _horizons[p.Next]);

                    if (now < due) break;

                    if ((now - due).TotalSeconds <= 60)
                    {
                        double cost =
                            _fee + 10 * _pipValue * _units;

                        double buy =
                            (bid - p.Ask) / _pip *
                            _pipValue * _units - cost;

                        double sell =
                            (p.Bid - ask) / _pip *
                            _pipValue * _units - cost;

                        double trend = p.Side > 0 ? buy : sell;
                        double counter = p.Side > 0 ? sell : buy;

                        Add(_stats[0, p.Next], trend, counter);

                        if (p.Affordable)
                            Add(_stats[1, p.Next], trend, counter);
                    }
                    else
                    {
                        _missing++;
                    }

                    p.Next++;
                }

                if (p.Next == _horizons.Length)
                    _pending.RemoveAt(i);
            }
        }

        private void Add(Stats s, double trend, double counter)
        {
            s.Count++;
            s.TrendNet += trend;
            s.CounterNet += counter;

            if (trend > 0) s.TrendWins++;
            if (counter > 0) s.CounterWins++;
        }

        protected override void OnStop()
        {
            if (!_ready) return;

            int censored = 0;

            foreach (var p in _pending)
                censored += _horizons.Length - p.Next;

            Print("V11 SUMMARY: samples={0}; riskPass={1}; spreadBlocked={2}; stale={3}; warmup={4}; missing={5}; censored={6}",
                _samples, _riskPass, _spreadBlocked,
                _stale, _warmup, _missing, censored);

            for (int g = 0; g < 2; g++)
            {
                for (int h = 0; h < 3; h++)
                {
                    var s = _stats[g, h];

                    double trendMean = s.Count > 0
                        ? s.TrendNet / s.Count : double.NaN;

                    double counterMean = s.Count > 0
                        ? s.CounterNet / s.Count : double.NaN;

                    Print(string.Format(
                        CultureInfo.InvariantCulture,
                        "V11 MARKOUT: group={0}; minutes={1}; count={2}; trendMean={3:F4}; counterMean={4:F4}; trendWins={5}; counterWins={6}",
                        g == 0 ? "all" : "riskPass",
                        _horizons[h], s.Count,
                        trendMean, counterMean,
                        s.TrendWins, s.CounterWins));
                }
            }

            StudyFinish();
            Print("V11 COMPLETE: no order operations.");
        }
    }
}