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

            Print("V11 COMPLETE: no order operations.");
        }
    }
}