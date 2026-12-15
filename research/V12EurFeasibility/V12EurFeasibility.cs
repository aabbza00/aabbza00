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
            ShadowEnter(model.Name,side,now,bid,ask,spread,fee,buy,sell);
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
            ShadowTick(now,bid,ask);
            V141Tick(now,bid,ask);
            EdgeTick(now,bid,ask);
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

        // V12.2: independent virtual ledgers, fixed minimum volume; no order API.
        private sealed class ShadowPosition {
            public DateTime Time;
            public int Side;
            public double Entry, Stop, Target, Cost, Budget;
        }
        private sealed class ShadowLedger {
            public string Name;
            public int Slip, HoldMinutes=60, CostBlocked, HeadroomBlocked; public double RR=2; public bool LongStudy;
            public DateTime Day;
            public double Balance=500, Peak=500, DayBase=500, LastMark=500, MaxDD, GrossWin, GrossLoss;
            public bool DailyHalt, Halt;
            public int Candidates, SpreadBlocked, RiskBlocked, Busy, HaltBlocked, Opened, Closed, Wins, Losses, Flat;
            public int Stops, Targets, Timeouts, DayExits, GuardExits, EndExits, OverBudget;
            public ShadowPosition P;
        }
        private readonly System.Collections.Generic.List<ShadowLedger> _shadow = new System.Collections.Generic.List<ShadowLedger>();
        private double _shadowBid, _shadowAsk;
        private void ShadowInit() {
            foreach(var model in _models)
                foreach(int slip in new[]{2,5,10})
                    _shadow.Add(new ShadowLedger {Name=model.Name,Slip=slip});
        }
        private double ShadowNet(ShadowPosition p,double exit) => p.Side*(exit-p.Entry)/_pip*_value-p.Cost;
        private void ShadowMark(ShadowLedger s,double equity) {
            s.LastMark=equity;
            s.Peak=Math.Max(s.Peak,equity);
            s.MaxDD=Math.Max(s.MaxDD,100*(s.Peak-equity)/s.Peak);
            if(equity<=s.DayBase*0.98) s.DailyHalt=true;
            if(equity<=s.Peak*0.90) s.Halt=true;
        }
        private void ShadowClose(ShadowLedger s,double exit,int reason) {
            var p=s.P;
            double net=ShadowNet(p,exit);
            s.Balance+=net; s.Closed++;
            if(net>1e-9){s.Wins++;s.GrossWin+=net;}
            else if(net < -1e-9){s.Losses++;s.GrossLoss-=net;}
            else s.Flat++;
            if(-net>p.Budget+1e-9) s.OverBudget++;
            switch(reason){case 0:s.Stops++;break;case 1:s.Targets++;break;case 2:s.Timeouts++;break;case 3:s.DayExits++;break;case 4:s.GuardExits++;break;case 5:s.EndExits++;break;}
            s.P=null;
            ShadowMark(s,s.Balance);
        }
        private void ShadowAdvance(ShadowLedger s,DateTime now,double bid,double ask) {
            bool newDay=s.Day!=now.Date;
            if(newDay){s.Day=now.Date;s.DayBase=s.LastMark;s.DailyHalt=false;}
            var p=s.P;
            if(p==null){ShadowMark(s,s.Balance);return;}
            double exit=p.Side>0?bid:ask;
            if(p.Side*(exit-p.Stop)<=0){ShadowClose(s,exit,0);return;}
            if(p.Side*(exit-p.Target)>=0){ShadowClose(s,p.Target,1);return;}
            if(newDay){ShadowClose(s,exit,3);return;}
            ShadowMark(s,s.Balance+ShadowNet(p,exit));
            if(s.Halt||s.DailyHalt){ShadowClose(s,exit,4);return;}
            if(now>=p.Time.AddMinutes(s.HoldMinutes)) ShadowClose(s,exit,2);
        }
        private void ShadowTick(DateTime now,double bid,double ask) {
            _shadowBid=bid;_shadowAsk=ask;
            foreach(var s in _shadow) ShadowAdvance(s,now,bid,ask);
        }
        private void ShadowEnter(string name,int side,DateTime now,double bid,double ask,double spread,double fee,double buy,double sell) {
            if(side==0)return;
            _shadowBid=bid;_shadowAsk=ask;
            foreach(var s in _shadow){
                if(s.Name!=name)continue;
                ShadowAdvance(s,now,bid,ask);s.Candidates++;
                if(s.Halt||s.DailyHalt){s.HaltBlocked++;continue;}
                if(spread>1.5){s.SpreadBlocked++;continue;}
                if(s.P!=null){s.Busy++;continue;}
                double entry=side>0?ask:bid;
                // Structural distance measured from mid, converted to entry-side price distance.
                double distance=(side>0?buy:sell)*_pip+(ask-bid)*0.5;
                double cost=fee+s.Slip*_value;
                double risk=distance/_pip*_value+cost;
                double budget=s.Balance*0.005;
                double headroom=Math.Min(s.Balance-s.DayBase*0.98,s.Balance-s.Peak*0.90);
                if(s.LongStudy){
                    double rawStop=side>0?buy:sell;
                    if(!Positive(rawStop)||spread+s.Slip+fee/_value>0.35*rawStop){s.CostBlocked++;continue;}
                    if(!Positive(distance)||!Positive(budget)||!Positive(risk)||risk>budget){s.RiskBlocked++;continue;}
                    if(risk>headroom){s.HeadroomBlocked++;continue;}
                }else if(!Positive(distance)||!Positive(budget)||!Positive(risk)||risk>Math.Min(budget,headroom)){s.RiskBlocked++;continue;}
                s.P=new ShadowPosition {Time=now,Side=side,Entry=entry,Stop=entry-side*distance,Target=entry+side*s.RR*distance,Cost=cost,Budget=budget};
                s.Opened++;
                ShadowMark(s,s.Balance+ShadowNet(s.P,side>0?bid:ask));
                if(s.Halt||s.DailyHalt)ShadowClose(s,side>0?bid:ask,4);
            }
        }
        private void ShadowFinish() {
            foreach(var s in _shadow){
                if(s.P!=null)ShadowClose(s,s.P.Side>0?_shadowBid:_shadowAsk,5);
                double pf=s.GrossLoss>0?s.GrossWin/s.GrossLoss:double.NaN;
                if(s.LongStudy){
                    Print(string.Format(CultureInfo.InvariantCulture,
                        "V12.3 SHADOW: model={0}; slip={1}; candidates={2}; spreadBlocked={3}; costBlocked={4}; riskBlocked={5}; headroomBlocked={6}; busy={7}; haltBlocked={8}; opened={9}; closed={10}; wins={11}; losses={12}; flat={13}; net={14:F5}; grossWin={15:F5}; grossLoss={16:F5}; pf={17:F5}; maxDD={18:F5}; overBudget={19}; stop={20}; target={21}; timeout={22}; dayExit={23}; guardExit={24}; endExit={25}; halted={26}",
                        s.Name,s.Slip,s.Candidates,s.SpreadBlocked,s.CostBlocked,s.RiskBlocked,s.HeadroomBlocked,s.Busy,s.HaltBlocked,s.Opened,s.Closed,s.Wins,s.Losses,s.Flat,s.Balance-500,s.GrossWin,s.GrossLoss,pf,s.MaxDD,s.OverBudget,s.Stops,s.Targets,s.Timeouts,s.DayExits,s.GuardExits,s.EndExits,s.Halt));
                    continue;
                }
                Print(string.Format(CultureInfo.InvariantCulture,
                    "V12.2 SHADOW: model={0}; slip={1}; candidates={2}; spreadBlocked={3}; riskBlocked={4}; busy={5}; haltBlocked={6}; opened={7}; closed={8}; wins={9}; losses={10}; flat={11}; net={12:F5}; grossWin={13:F5}; grossLoss={14:F5}; pf={15:F5}; maxDD={16:F5}; overBudget={17}; stop={18}; target={19}; timeout={20}; dayExit={21}; guardExit={22}; endExit={23}; halted={24}",
                    s.Name,s.Slip,s.Candidates,s.SpreadBlocked,s.RiskBlocked,s.Busy,s.HaltBlocked,s.Opened,s.Closed,s.Wins,s.Losses,s.Flat,s.Balance-500,s.GrossWin,s.GrossLoss,pf,s.MaxDD,s.OverBudget,s.Stops,s.Targets,s.Timeouts,s.DayExits,s.GuardExits,s.EndExits,s.Halt));
            }
            Print("V12.2 COMPLETE: virtual ledgers only; no order operations.");
        }
        // V12.3: M5 host, decisions only on freshly closed M15 bars.
        private Bars _h4;
        private ExponentialMovingAverage _h4Ema, _m15Ema;
        private int _lastM15 = -1, _longReady, _longWarmup, _longGap, _longOutside, _longInvalid;
        private void LongInit() {
            _h4 = MarketData.GetBars(TimeFrame.Hour4);
            _h4Ema = Indicators.ExponentialMovingAverage(_h4.ClosePrices,50);
            _m15Ema = Indicators.ExponentialMovingAverage(_m15.ClosePrices,20);
            foreach(string name in new[]{"m15_pullback_rr2","m15_pullback_rr3","m15_breakout_rr2","m15_breakout_rr3"})
                foreach(int slip in new[]{2,5,10})
                    _shadow.Add(new ShadowLedger {Name=name,Slip=slip,LongStudy=true,HoldMinutes=240,RR=name.EndsWith("rr3")?3:2});
        }
        private void LongBar(DateTime now,double bid,double ask,double spread,double fee) {
            DateTime cutoff=Bars.OpenTimes.Last(0).AddMinutes(5);
            if(cutoff.Minute%15!=0)return;
            int m=ClosedIndex(_m15,cutoff,15);
            if(m<20){_longWarmup++;return;}
            if(m<=_lastM15)return;
            _lastM15=m;
            if(_m15.OpenTimes[m].AddMinutes(15)!=cutoff){_longGap++;return;}
            // Restrict to a fixed UTC window to avoid planned overnight holding.
            if(now.Hour<7||now.Hour>=16){_longOutside++;return;}
            int h=ClosedIndex(_h1,cutoff,60), q=ClosedIndex(_h4,cutoff,240);
            if(h<199||q<49){_longWarmup++;return;}
            double hc=_h1.ClosePrices[h], f=_hFast.Result[h], s=_hSlow.Result[h];
            double qc=_h4.ClosePrices[q], qe=_h4Ema.Result[q];
            double c=_m15.ClosePrices[m], prev=_m15.ClosePrices[m-1];
            double e=_m15Ema.Result[m], pe=_m15Ema.Result[m-1];
            if(!Positive(hc)||!Positive(f)||!Positive(s)||!Positive(qc)||!Positive(qe)||!Positive(c)||!Positive(prev)||!Positive(e)||!Positive(pe)){_longInvalid++;return;}
            double hi=double.NegativeInfinity,lo=double.PositiveInfinity,tr=0;
            double swingHi=double.NegativeInfinity,swingLo=double.PositiveInfinity;
            for(int j=m;j>m-14;j--){
                double a=_m15.HighPrices[j],b=_m15.LowPrices[j],pc=_m15.ClosePrices[j-1];
                if(!Positive(a)||!Positive(b)||!Positive(pc)||a<b){_longInvalid++;return;}
                tr+=Math.Max(a-b,Math.Max(Math.Abs(a-pc),Math.Abs(b-pc)));
                if(j>m-3){swingHi=Math.Max(swingHi,a);swingLo=Math.Min(swingLo,b);}
                if(j<m&&j>=m-8){hi=Math.Max(hi,a);lo=Math.Min(lo,b);}
            }
            double atr=tr/14; // simple average of true range on 14 closed M15 bars
            if(!Positive(atr)){_longInvalid++;return;}
            _longReady++;
            int trend=hc>f&&f>s&&qc>qe?1:hc<f&&f<s&&qc<qe?-1:0;
            int pull=trend==1&&prev<=pe&&c>e?1:trend==-1&&prev>=pe&&c<e?-1:0;
            int brk=trend==1&&c>hi&&prev<=hi?1:trend==-1&&c<lo&&prev>=lo?-1:0;
            double mid=(bid+ask)/2;
            double buy=Math.Max(atr,mid-swingLo+0.2*atr)/_pip;
            double sell=Math.Max(atr,swingHi-mid+0.2*atr)/_pip;
            EdgeBar(m,now,bid,ask,spread,fee,hi,lo,buy,sell);
            foreach(string rr in new[]{"rr2","rr3"}){
                ShadowEnter("m15_pullback_"+rr,pull,now,bid,ask,spread,fee,buy,sell);
                ShadowEnter("m15_breakout_"+rr,brk,now,bid,ask,spread,fee,buy,sell);
            }
        }
        // V13.0: new, fixed hypotheses with paired opposite-direction controls.
        // No order API, no virtual SL/TP: fixed-horizon quote markouts only.
        private sealed class EdgePending {
            public DateTime Time;
            public int Side, Next;
            public double Bid, Ask, Fee;
            public bool BothFit;
        }
        private sealed class EdgeStats {
            public int N, Wins2A, Wins2B;
            public double MidA, QuoteA, QuoteB, Net2A, Net2B, Net5A, Net5B;
        }
        private sealed class EdgeModel {
            public string Name;
            public int Candidates, SpreadBlocked, Busy, Opened, BothFit, Missing;
            public EdgePending P;
            public readonly EdgeStats[,] Stats = new EdgeStats[2,2];
            public EdgeModel(string name) {
                Name=name;
                for(int g=0;g<2;g++) for(int h=0;h<2;h++) Stats[g,h]=new EdgeStats();
            }
        }
        private readonly EdgeModel[] _edges = {new EdgeModel("failed_range"),new EdgeModel("compression_break")};
        private readonly int[] _edgeMinutes = {60,240};
        private void EdgeBar(int m,DateTime now,double bid,double ask,double spread,double fee,double hi,double lo,double buy,double sell) {
            // Prior range is the eight CLOSED M15 bars before the signal bar.
            // Prior ATR proxy uses 14 true ranges, excluding the signal bar.
            double prior=0;
            for(int j=m-1;j>=m-14;j--) {
                double h=_m15.HighPrices[j], l=_m15.LowPrices[j], pc=_m15.ClosePrices[j-1];
                if(!Positive(h)||!Positive(l)||!Positive(pc)||h<l)return;
                prior+=Math.Max(h-l,Math.Max(Math.Abs(h-pc),Math.Abs(l-pc)));
            }
            prior/=14;
            if(!Positive(prior)||!Positive(hi)||!Positive(lo)||hi<=lo)return;
            double c=_m15.ClosePrices[m], h0=_m15.HighPrices[m], l0=_m15.LowPrices[m];
            if(!Positive(c)||!Positive(h0)||!Positive(l0)||h0<l0)return;
            // Failed break: breach one side of prior range and close back inside.
            int failed = l0<lo && h0<=hi && c>=lo && c<=hi ? 1 :
                         h0>hi && l0>=lo && c>=lo && c<=hi ? -1 : 0;
            // Compression break: prior range <= 3 prior ATR, close outside it.
            int compression = hi-lo<=3*prior ? (c>hi?1:c<lo?-1:0) : 0;
            EdgeEnter(_edges[0],failed,now,bid,ask,spread,fee,buy,sell);
            EdgeEnter(_edges[1],compression,now,bid,ask,spread,fee,buy,sell);
        }
        private void EdgeEnter(EdgeModel e,int side,DateTime now,double bid,double ask,double spread,double fee,double buy,double sell) {
            if(side==0)return;
            e.Candidates++;
            if(spread>1.5){e.SpreadBlocked++;return;}
            if(e.P!=null){e.Busy++;return;}
            // Fixed $500 reference, minimum lot. Both directions must fit the same
            // $2.50 budget with 5-pip reserve to enter the paired risk-fit cohort.
            bool fit=Risk(buy,spread,5,_value,fee)<=Budget && Risk(sell,spread,5,_value,fee)<=Budget;
            e.Opened++;
            if(fit)e.BothFit++;
            e.P=new EdgePending{Time=now,Side=side,Bid=bid,Ask=ask,Fee=fee,BothFit=fit};
        }
        private void EdgeTick(DateTime now,double bid,double ask) {
            foreach(var e in _edges) {
                var p=e.P;
                if(p==null)continue;
                while(p.Next<_edgeMinutes.Length) {
                    DateTime due=p.Time.AddMinutes(_edgeMinutes[p.Next]);
                    if(now<due)break;
                    if((now-due).TotalSeconds>60)e.Missing++;
                    else {
                        double buy=(bid-p.Ask)/_pip*_value, sell=(p.Bid-ask)/_pip*_value;
                        double mid=p.Side*((bid+ask-p.Bid-p.Ask)/2)/_pip*_value;
                        double a=p.Side>0?buy:sell, b=p.Side>0?sell:buy;
                        EdgeAdd(e.Stats[0,p.Next],mid,a,b,p.Fee);
                        if(p.BothFit)EdgeAdd(e.Stats[1,p.Next],mid,a,b,p.Fee);
                    }
                    p.Next++;
                }
                if(p.Next==_edgeMinutes.Length)e.P=null;
            }
        }
        private void EdgeAdd(EdgeStats s,double mid,double a,double b,double fee) {
            s.N++;s.MidA+=mid;s.QuoteA+=a;s.QuoteB+=b;
            double a2=a-fee-2*_value,b2=b-fee-2*_value;
            s.Net2A+=a2;s.Net2B+=b2;s.Net5A+=a-fee-5*_value;s.Net5B+=b-fee-5*_value;
            if(a2>0)s.Wins2A++;if(b2>0)s.Wins2B++;
        }
        private void EdgeFinish() {
            foreach(var e in _edges) {
                int censored=e.P==null?0:_edgeMinutes.Length-e.P.Next;
                Print(string.Format(CultureInfo.InvariantCulture,"V13 SIGNAL: model={0}; candidates={1}; spreadBlocked={2}; busy={3}; opened={4}; bothFit={5}; missing={6}; censored={7}",e.Name,e.Candidates,e.SpreadBlocked,e.Busy,e.Opened,e.BothFit,e.Missing,censored));
                for(int g=0;g<2;g++) for(int h=0;h<2;h++) {
                    var s=e.Stats[g,h];
                    double Avg(double x)=>s.N>0?x/s.N:double.NaN;
                    Print(string.Format(CultureInfo.InvariantCulture,"V13 EDGE: model={0}; group={1}; minutes={2}; n={3}; midA={4:F6}; quoteA={5:F6}; quoteB={6:F6}; net2A={7:F6}; net2B={8:F6}; net5A={9:F6}; net5B={10:F6}; wins2A={11}; wins2B={12}",e.Name,g==0?"all":"bothFit",_edgeMinutes[h],s.N,Avg(s.MidA),Avg(s.QuoteA),Avg(s.QuoteB),Avg(s.Net2A),Avg(s.Net2B),Avg(s.Net5A),Avg(s.Net5B),s.Wins2A,s.Wins2B));
                }
            }
            Print("V13 COMPLETE: paired markouts only; no order operations.");
        }
        // V14.0: risk/cost feasibility only; sample each freshly closed H1/H4 bar once.
        // All distances measured from entry mid; spread is reserved once, separately.
        private sealed class V14Row {
            public int N, Pass2, Pass5, Pass10, Joint2, Joint5, Joint10;
            public double StopSum, RiskSum, MaxStop;
        }
        private sealed class V14Frame {
            public string Name;
            public int Minutes, Ready, Warmup, Invalid, Gap;
            public DateTime LastSeen = DateTime.MinValue;
            public readonly V14Row[] Rows = {new V14Row(),new V14Row(),new V14Row(),new V14Row(),new V14Row()};
            public V14Frame(string name,int minutes) { Name=name; Minutes=minutes; }
        }
        private readonly V14Frame _v14H1=new V14Frame("H1",60), _v14H4=new V14Frame("H4",240);
        private readonly string[] _v14Names={"atr1","atr15","structure_buy","structure_sell","structure_both"};
        private void V14Bar(DateTime now,double bid,double ask,double spread,double fee) {
            DateTime cutoff=Bars.OpenTimes.Last(0).AddMinutes(5);
            V14Sample(_v14H1,_h1,cutoff,bid,ask,spread,fee);
            V14Sample(_v14H4,_h4,cutoff,bid,ask,spread,fee);
        }
        private void V14Sample(V14Frame f,Bars bars,DateTime cutoff,double bid,double ask,double spread,double fee) {
            int i=ClosedIndex(bars,cutoff,f.Minutes);
            if(i<0 || i>=bars.Count)return;
            DateTime closed=bars.OpenTimes[i].AddMinutes(f.Minutes);
            if(closed<=f.LastSeen)return;
            f.LastSeen=closed;
            // Do not substitute a stale quote or use a still-forming higher-timeframe bar.
            if(closed!=cutoff){f.Gap++;return;}
            if(i<14){f.Warmup++;return;}
            double tr=0,lo=double.PositiveInfinity,hi=double.NegativeInfinity;
            for(int j=i;j>i-14;j--){
                double h=bars.HighPrices[j],l=bars.LowPrices[j],pc=bars.ClosePrices[j-1];
                if(!Positive(h)||!Positive(l)||!Positive(pc)||h<l){f.Invalid++;return;}
                tr+=Math.Max(h-l,Math.Max(Math.Abs(h-pc),Math.Abs(l-pc)));
                if(j>i-3){lo=Math.Min(lo,l);hi=Math.Max(hi,h);}
            }
            double atr=tr/14, mid=(bid+ask)/2;
            if(!Positive(atr)||!Positive(mid)||!double.IsFinite(spread)||spread<0||!Positive(fee)){f.Invalid++;return;}
            double buy=Math.Max(atr,mid-lo+0.2*atr)/_pip;
            double sell=Math.Max(atr,hi-mid+0.2*atr)/_pip;
            f.Ready++;
            if(f.Minutes==60) V141Enter(bars,i,bid,ask,spread,fee,atr);
            V14Add(f.Rows[0],atr/_pip,spread,fee);
            V14Add(f.Rows[1],1.5*atr/_pip,spread,fee);
            V14Add(f.Rows[2],buy,spread,fee);
            V14Add(f.Rows[3],sell,spread,fee);
            // For paired controls, BOTH sides must pass risk and cost independently.
            V14Add(f.Rows[4],Math.Max(buy,sell),spread,fee,Math.Min(buy,sell));
        }
        private void V14Add(V14Row r,double stop,double spread,double fee,double costStop=0) {
            if(costStop<=0)costStop=stop;
            double risk2=Risk(stop,spread,2,_value,fee);
            double risk5=Risk(stop,spread,5,_value,fee);
            double risk10=Risk(stop,spread,10,_value,fee);
            double denom=costStop*_value;
            // Cost-to-stop proxy: full spread + round-trip fee + slip reserve <=35% of SL value.
            r.N++;r.StopSum+=stop;r.RiskSum+=risk2;r.MaxStop=Math.Max(r.MaxStop,stop);
            if(risk2<=Budget){r.Pass2++;if(spread<=1.5 && ((spread+2)*_value+fee)<=0.35*denom)r.Joint2++;}
            if(risk5<=Budget){r.Pass5++;if(spread<=1.5 && ((spread+5)*_value+fee)<=0.35*denom)r.Joint5++;}
            if(risk10<=Budget){r.Pass10++;if(spread<=1.5 && ((spread+10)*_value+fee)<=0.35*denom)r.Joint10++;}
        }
        private void V14Finish() {
            foreach(var f in new[]{_v14H1,_v14H4}){
                Print(string.Format(CultureInfo.InvariantCulture,"V14 FRAME: tf={0}; ready={1}; warmup={2}; gap={3}; invalid={4}",f.Name,f.Ready,f.Warmup,f.Gap,f.Invalid));
                for(int i=0;i<f.Rows.Length;i++){
                    var r=f.Rows[i];
                    Print(string.Format(CultureInfo.InvariantCulture,"V14 ROW: tf={0}; model={1}; n={2}; pass2={3}; pass5={4}; pass10={5}; joint2={6}; joint5={7}; joint10={8}; avgStop={9:F6}; maxStop={10:F6}; avgRisk2={11:F6}",f.Name,_v14Names[i],r.N,r.Pass2,r.Pass5,r.Pass10,r.Joint2,r.Joint5,r.Joint10,r.N>0?r.StopSum/r.N:0,r.MaxStop,r.N>0?r.RiskSum/r.N:0));
                }
            }
            Print("V14 COMPLETE: feasibility only; no order operations.");
        }
        // V14.1: predeclared H1 ATR1.5 fallback, separate non-overlapping horizon ledgers.
        // Markouts only: no orders, no SL/TP simulation and no account mutations.
        private sealed class V141Sample {
            public DateTime Due;
            public int Side, RandomSide;
            public double Bid, Ask, Fee;
        }
        private sealed class V141Horizon {
            public readonly int Hours;
            public readonly Random Rng;
            public int Eligible, Outside, Invalid, Busy, Opened, N, Missing, Wins5;
            public double SumA2, SumB2, SumA5, SumB5, SumRandom5, SumMid;
            public V141Sample P;
            public V141Horizon(int hours) { Hours=hours; Rng=new Random(140100+hours); }
        }
        private readonly V141Horizon[] _v141 = {new V141Horizon(4),new V141Horizon(8)};
        private void V141Enter(Bars bars,int i,double bid,double ask,double spread,double fee,double atr) {
            double stop=1.5*atr/_pip;
            if(spread>1.5 || Risk(stop,spread,5,_value,fee)>Budget ||
                (spread+5)*_value+fee>0.35*stop*_value)return;
            DateTime now=Server.TimeInUtc;
            double a=bars.ClosePrices[i], b=bars.ClosePrices[i-12];
            foreach(var h in _v141) {
                h.Eligible++;
                // No overnight or rollover: complete before 21 UTC on the same weekday.
                DateTime due=now.AddHours(h.Hours);
                if(now.DayOfWeek==DayOfWeek.Saturday || now.DayOfWeek==DayOfWeek.Sunday ||
                    due.Date!=now.Date || due.TimeOfDay>=TimeSpan.FromHours(21)) {h.Outside++;continue;}
                if(!Positive(a)||!Positive(b)||a==b||bars.OpenTimes[i]-bars.OpenTimes[i-12]!=TimeSpan.FromHours(12)) {h.Invalid++;continue;}
                if(h.P!=null){h.Busy++;continue;}
                h.Opened++;
                h.P=new V141Sample {Due=due, Side=a>b?1:-1, RandomSide=h.Rng.Next(2)==0?1:-1,Bid=bid,Ask=ask,Fee=fee};
            }
        }
        private void V141Tick(DateTime now,double bid,double ask) {
            foreach(var h in _v141) {
                var p=h.P;
                if(p==null||now<p.Due)continue;
                h.P=null;
                if((now-p.Due).TotalSeconds>60){h.Missing++;continue;}
                double buy=(bid-p.Ask)/_pip*_value, sell=(p.Bid-ask)/_pip*_value;
                double a=p.Side>0?buy:sell, b=p.Side>0?sell:buy;
                double mid=p.Side*((bid+ask)-(p.Bid+p.Ask))/2/_pip*_value;
                double random=p.RandomSide>0?buy:sell;
                double c2=p.Fee+2*_value,c5=p.Fee+5*_value;
                h.N++;h.SumMid+=mid;h.SumA2+=a-c2;h.SumB2+=b-c2;
                h.SumA5+=a-c5;h.SumB5+=b-c5;h.SumRandom5+=random-c5;
                if(a-c5>0)h.Wins5++;
            }
        }
        private void V141Finish() {
            foreach(var h in _v141) {
                double Avg(double x)=>h.N>0?x/h.N:double.NaN;
                Print(string.Format(CultureInfo.InvariantCulture,
                    "V14.1 EDGE: hours={0}; eligible={1}; outside={2}; invalid={3}; busy={4}; opened={5}; n={6}; missing={7}; censored={8}; midA={9:F6}; net2A={10:F6}; net2B={11:F6}; net5A={12:F6}; net5B={13:F6}; random5={14:F6}; wins5={15}",
                    h.Hours,h.Eligible,h.Outside,h.Invalid,h.Busy,h.Opened,h.N,h.Missing,h.P==null?0:1,Avg(h.SumMid),Avg(h.SumA2),Avg(h.SumB2),Avg(h.SumA5),Avg(h.SumB5),Avg(h.SumRandom5),h.Wins5));
            }
            Print("V14.1 COMPLETE: markouts only; no order operations.");
        }
        // V15.0: export closed M5 bar data and first available post-close quote.
        // Research only. A stale quote is not an executable entry at the bar close.
        private long _v15LastOpen = long.MinValue;
        private int _v15Seen, _v15Emitted, _v15Invalid;
        private static long V15Millis(DateTime time) =>
            new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        private void V15ExportBar() {
            _v15Seen++;
            if (Bars.Count < 1) { _v15Invalid++; return; }
            long open = V15Millis(Bars.OpenTimes.Last(0)), quote = V15Millis(Server.TimeInUtc);
            double o=Bars.OpenPrices.Last(0), h=Bars.HighPrices.Last(0), l=Bars.LowPrices.Last(0), c=Bars.ClosePrices.Last(0);
            double v=Bars.TickVolumes.Last(0), bid=Symbol.Bid, ask=Symbol.Ask;
            if(open<=_v15LastOpen || quote<open+300000 || !Positive(o)||!Positive(h)||!Positive(l)||!Positive(c)||
                h<Math.Max(o,c)||l>Math.Min(o,c)||!double.IsFinite(v)||v<0||!Positive(bid)||!Positive(ask)||ask<bid) {
                _v15Invalid++; return;
            }
            _v15LastOpen=open;
            _v15Emitted++;
            Print(string.Format(CultureInfo.InvariantCulture,"V15.0 BAR: {0},{1},{2:R},{3:R},{4:R},{5:R},{6:R},{7:R},{8:R}",
                open,quote,o,h,l,c,v,bid,ask));
        }
        private void V15ExportFinish() {
            Print(string.Format(CultureInfo.InvariantCulture,"V15.0 SUMMARY: seen={0}; emitted={1}; invalid={2}",_v15Seen,_v15Emitted,_v15Invalid));
            Print("V15.0 COMPLETE: local bar export only; no order operations.");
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
            ShadowInit();
            LongInit();
            _ready = true;
            Print("START: Demo only; mode={0}; currency=USD; equity=500; V12 research only.", RunningMode);
            Print(string.Format(CultureInfo.InvariantCulture,"V12 CONTRACT: minUnits={0}; lot={1}; pip={2}; pipValueMin={3}; budget=2.5",_units,_lot,_pip,_value));
        }
        protected override void OnBarClosed()
        {
            if (!_ready) return;
            V15ExportBar();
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
            LongBar(now,bid,ask,spread,fee);
            V14Bar(now,bid,ask,spread,fee);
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
            ShadowFinish();
            EdgeFinish();
            V14Finish();
            V141Finish();
            V15ExportFinish();
            Print(string.Format(CultureInfo.InvariantCulture,"V12.3 SUMMARY: ready={0}; warmup={1}; gap={2}; outside={3}; invalid={4}",_longReady,_longWarmup,_longGap,_longOutside,_longInvalid));
            Print("V12.3 COMPLETE: virtual ledgers only; no order operations.");
            Print("V12 COMPLETE: no order operations; utc=" + Server.TimeInUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",CultureInfo.InvariantCulture));
        }
    }
}