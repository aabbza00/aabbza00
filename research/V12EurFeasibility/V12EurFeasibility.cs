using System;
using System.Globalization;
using cAlgo.API;
using cAlgo.API.Indicators;
using cAlgo.API.Internals;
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
        // V12.1: independent signal markouts; no virtual or real portfolio orders.
        private Bars _h1, _m15;
        private ExponentialMovingAverage _hFast, _hSlow;
        private RelativeStrengthIndex _rsi;
        private StochasticOscillator _sto;
        private int _studyReadyBars, _studyWarmup, _studyInvalid;
        private sealed class SignalSample {
            public DateTime Time;
            public int Side, Next;
            public double Bid, Ask, Fee;
        }
        private sealed class HorizonStats {
            public int N, Wins2, Wins5, Wins10;
            public double Quote, Net2, Net5, Net10;
        }
        private sealed class SignalModel {
            public string Name;
            public int Candidates, SpreadBlocked, RiskBlocked, Busy, Opened, Missing, Pass5, Pass10;
            public SignalSample Pending;
            public readonly HorizonStats[] H = {new HorizonStats(),new HorizonStats()};
            public SignalModel(string name) { Name = name; }
        }
        private readonly SignalModel[] _models = {
            new SignalModel("trend_pullback"),new SignalModel("trend_breakout"),new SignalModel("neutral_reversal")
        };
        private readonly int[] _markMinutes = {30,60};
        private void StudyInit() {
            _h1 = MarketData.GetBars(TimeFrame.Hour);
            _m15 = MarketData.GetBars(TimeFrame.Minute15);
            _hFast = Indicators.ExponentialMovingAverage(_h1.ClosePrices,50);
            _hSlow = Indicators.ExponentialMovingAverage(_h1.ClosePrices,200);
            _rsi = Indicators.RelativeStrengthIndex(Bars.ClosePrices,14);
            _sto = Indicators.StochasticOscillator(9,3,3,MovingAverageType.Simple);
        }
        private static int ClosedIndex(Bars bars, DateTime cutoff, int minutes) {
            int i = bars.OpenTimes.GetIndexByTime(cutoff);
            if (i >= bars.Count) return -1;
            while (i >= 0 && bars.OpenTimes[i].AddMinutes(minutes) > cutoff) i--;
            return i;
        }
        private void StudyBar(DateTime now,double bid,double ask,double atr,double spread,double fee,double buy,double sell) {
            DateTime open = Bars.OpenTimes.Last(0);
            int h = ClosedIndex(_h1,open.AddMinutes(5),60);
            int m = ClosedIndex(_m15,open,15);
            if (h < 199 || m < 3) { _studyWarmup++; return; }
            double hc = _h1.ClosePrices[h], f = _hFast.Result[h], s = _hSlow.Result[h];
            double r = _rsi.Result.Last(0), k = _sto.PercentK.Last(0), d = _sto.PercentD.Last(0);
            double pk = _sto.PercentK.Last(1), pd = _sto.PercentD.Last(1), close = Bars.ClosePrices.Last(0);
            double hi = double.NegativeInfinity, lo = double.PositiveInfinity;
            for(int i=0;i<4;i++) {
                hi=Math.Max(hi,_m15.HighPrices[m-i]); lo=Math.Min(lo,_m15.LowPrices[m-i]);
            }
            if (!Positive(hc)||!Positive(f)||!Positive(s)||!Positive(close)||!Positive(hi)||!Positive(lo)||hi<lo||
                !double.IsFinite(r)||!double.IsFinite(k)||!double.IsFinite(d)||!double.IsFinite(pk)||!double.IsFinite(pd)) { _studyInvalid++; return; }
            _studyReadyBars++;
            int trend = hc>f && f>s ? 1 : hc<f && f<s ? -1 : 0;
            bool up = pk<=pd && k>d, down = pk>=pd && k<d;
            int pull = trend==1 && up && pk<=30 && r>=45 && r<=65 ? 1 : trend==-1 && down && pk>=70 && r>=35 && r<=55 ? -1 : 0;
            double prev = Bars.ClosePrices.Last(1);
            int breakout = trend==1 && close>hi && prev<=hi ? 1 : trend==-1 && close<lo && prev>=lo ? -1 : 0;
            int reversal = trend==0 && up && pk<=20 && r<=40 ? 1 : trend==0 && down && pk>=80 && r>=60 ? -1 : 0;
            StudyEnter(_models[0],pull,now,bid,ask,spread,fee,buy,sell);
            StudyEnter(_models[1],breakout,now,bid,ask,spread,fee,buy,sell);
            StudyEnter(_models[2],reversal,now,bid,ask,spread,fee,buy,sell);
        }
        private void StudyEnter(SignalModel model,int side,DateTime now,double bid,double ask,double spread,double fee,double buy,double sell) {
            if (side==0) return;
            model.Candidates++;
            if (spread>1.5) { model.SpreadBlocked++; return; }
            double stop = side>0 ? buy : sell;
            if (Risk(stop,spread,2,_value,fee)>Budget) { model.RiskBlocked++; return; }
            if (model.Pending!=null) { model.Busy++; return; }
            if (Risk(stop,spread,5,_value,fee)<=Budget) model.Pass5++;
            if (Risk(stop,spread,10,_value,fee)<=Budget) model.Pass10++;
            model.Opened++;
            model.Pending=new SignalSample {Time=now,Side=side,Bid=bid,Ask=ask,Fee=fee};
        }
        protected override void OnTick() {
            if (!_ready) return;
            var now=Server.TimeInUtc;
            double bid=Symbol.Bid, ask=Symbol.Ask;
            if (!Positive(bid)||!Positive(ask)||ask<bid) return;
            foreach(var model in _models) {
                var p=model.Pending;
                if (p==null) continue;
                while(p.Next<_markMinutes.Length) {
                    DateTime due=p.Time.AddMinutes(_markMinutes[p.Next]);
                    if(now<due) break;
                    if((now-due).TotalSeconds>60) model.Missing++;
                    else {
                        double q=(p.Side>0 ? bid-p.Ask : p.Bid-ask)/_pip*_value;
                        var h=model.H[p.Next];
                        double a=q-p.Fee-2*_value, b=q-p.Fee-5*_value, c=q-p.Fee-10*_value;
                        h.N++; h.Quote+=q; h.Net2+=a; h.Net5+=b; h.Net10+=c;
                        if(a>0) h.Wins2++; if(b>0) h.Wins5++; if(c>0) h.Wins10++;
                    }
                    p.Next++;
                }
                if(p.Next==_markMinutes.Length) model.Pending=null;
            }
        }
        private void StudyFinish() {
            Print(string.Format(CultureInfo.InvariantCulture,"V12.1 SUMMARY: ready={0}; warmup={1}; invalid={2}",_studyReadyBars,_studyWarmup,_studyInvalid));
            foreach(var model in _models) {
                int censored=model.Pending==null ? 0 : _markMinutes.Length-model.Pending.Next;
                Print(string.Format(CultureInfo.InvariantCulture,"V12.1 SIGNAL: model={0}; candidates={1}; spreadBlocked={2}; riskBlocked={3}; busy={4}; opened={5}; pass5={6}; pass10={7}; missing={8}; censored={9}",model.Name,model.Candidates,model.SpreadBlocked,model.RiskBlocked,model.Busy,model.Opened,model.Pass5,model.Pass10,model.Missing,censored));
                for(int j=0;j<_markMinutes.Length;j++) {
                    var h=model.H[j];
                    double Avg(double x)=>h.N>0?x/h.N:double.NaN;
                    Print(string.Format(CultureInfo.InvariantCulture,"V12.1 MARKOUT: model={0}; minutes={1}; n={2}; quoteMean={3:F5}; net2={4:F5}; net5={5:F5}; net10={6:F5}; wins2={7}; wins5={8}; wins10={9}",model.Name,_markMinutes[j],h.N,Avg(h.Quote),Avg(h.Net2),Avg(h.Net5),Avg(h.Net10),h.Wins2,h.Wins5,h.Wins10));
                }
            }
            Print("V12.1 COMPLETE: no order operations.");
        }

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
            StudyInit();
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
            StudyBar(now,bid,ask,atr,spread,fee,buy,sell);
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
            StudyFinish();
            Print("V12 COMPLETE: no order operations; utc=" + Server.TimeInUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",CultureInfo.InvariantCulture));
        }
    }
}