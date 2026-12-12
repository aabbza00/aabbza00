using System;
using System.Linq;
using cAlgo.API;
using cAlgo.API.Indicators;
using XauDemo;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class XauDemoBot : Robot
    {
        public const string OrderLabel = "XAU_DEMO_V6";
        private const int WarmupBars = 602;

        [Parameter("Backtest Only", DefaultValue = true)]
        public bool BacktestOnly { get; set; }

        [Parameter("Risk % (max 0.5)", DefaultValue = 0.5, MinValue = 0.01, MaxValue = 0.5)]
        public double RiskPercent { get; set; }

        [Parameter("Daily Loss % (max 2)", DefaultValue = 2, MinValue = 0.2, MaxValue = 2)]
        public double DailyLossPercent { get; set; }

        [Parameter("Peak DD % (max 10)", DefaultValue = 10, MinValue = 0.5, MaxValue = 10)]
        public double MaximumDrawdownPercent { get; set; }

        [Parameter("Max Spread (pips)", DefaultValue = 50, MinValue = 0.1)]
        public double MaxSpreadPips { get; set; }

        [Parameter("Max Spread / ATR", DefaultValue = 0.1, MinValue = 0.01, MaxValue = 0.25)]
        public double MaxSpreadAtrRatio { get; set; }

        [Parameter("Slippage Reserve (pips)", DefaultValue = 10, MinValue = 0)]
        public double SlippagePips { get; set; }

        [Parameter("Round-trip Fee / Lot (account currency)", DefaultValue = 30, MinValue = 0)]
        public double FeePerLot { get; set; }

        private RiskState _state;
        private RiskSettings _settings;
        private ExponentialMovingAverage _fast, _slow;
        private RelativeStrengthIndex _rsi;
        private StochasticOscillator _stochastic;
        private AverageTrueRange _atr;
        private string _storageKey, _saved;
        private bool _ready, _storageFault;
        private bool Simulation => RunningMode != RunningMode.RealTime;
        private DateTime UtcNow => Server.TimeInUtc;

        protected override void OnStart()
        {
            // No parameter can bypass this guard, including during backtesting.
            if (!DemoAccount()) return;
            if (BacktestOnly && !Simulation) { Print("BLOCKED: Backtest Only is enabled."); Stop(); return; }
            if (SymbolName != "XAUUSD" || TimeFrame != TimeFrame.Minute15)
            { Print("BLOCKED: XAUUSD / M15 required (exact symbol name)."); Stop(); return; }
            _settings = new RiskSettings { TradePercent = RiskPercent, DailyPercent = DailyLossPercent,
                DrawdownPercent = MaximumDrawdownPercent };
            if (!_settings.Valid || !Numbers.Positive(MaxSpreadPips) || !Numbers.Positive(MaxSpreadAtrRatio) ||
                MaxSpreadAtrRatio > 0.25 || !Numbers.Finite(SlippagePips) || SlippagePips < 0 ||
                !Numbers.Finite(FeePerLot) || FeePerLot < 0 || !Numbers.Positive(Account.Equity))
            { Print("BLOCKED: invalid parameters/equity."); Stop(); return; }

            _storageKey = "XauDemoV6 " + Account.BrokerName + " " + Account.Number + " " + SymbolName;
            _state = new RiskState(UtcNow, Account.Equity);
            bool hadState = false;
            if (!Simulation)
            {
                try
                {
                    LocalStorage.Reload(LocalStorageScope.Type);
                    var saved = LocalStorage.GetString(_storageKey, LocalStorageScope.Type);
                    if (!string.IsNullOrEmpty(saved))
                    {
                        _state = RiskState.Decode(saved, UtcNow);
                        hadState = true;
                    }
                }
                catch (Exception ex)
                {
                    _storageFault = true;
                    _state.Halt();
                    Print("HALT: cannot restore risk state; original data retained. {0}", ex.Message);
                }
            }
            // Never invent a new risk baseline around an inherited position.
            if (!hadState && (OwnedPositions().Length > 0 || OwnedPending().Length > 0)) _state.Halt();
            _fast = Indicators.ExponentialMovingAverage(Bars.ClosePrices, 50);
            _slow = Indicators.ExponentialMovingAverage(Bars.ClosePrices, 200);
            _rsi = Indicators.RelativeStrengthIndex(Bars.ClosePrices, 14);
            _stochastic = Indicators.StochasticOscillator(9, 3, 3, MovingAverageType.Simple);
            _atr = Indicators.AverageTrueRange(14, MovingAverageType.WilderSmoothing);
            _ready = true;
            Timer.Start(TimeSpan.FromSeconds(1));
            RefreshSafety();
            Print("START: Demo only; mode={0}; currency={1}; equity={2}; one instance per account required.",
                RunningMode, Account.Asset.Name, Account.Equity);
        }

        private bool DemoAccount()
        {
            if (!Account.IsLive) return true;
            _ready = false;
            Print("BLOCKED: Live accounts are prohibited; no trade operation performed.");
            Stop();
            return false;
        }

        private Position[] OwnedPositions() => Positions.Where(p => p.Label == OrderLabel && p.SymbolName == SymbolName).ToArray();
        private PendingOrder[] OwnedPending() => PendingOrders.Where(p => p.Label == OrderLabel && p.SymbolName == SymbolName).ToArray();

        private bool SaveState()
        {
            if (Simulation) return true; // Each backtest has independent, in-memory state.
            if (_storageFault) return false;
            var encoded = _state.Encode();
            if (encoded == _saved) return true;
            try
            {
                LocalStorage.SetString(_storageKey, encoded, LocalStorageScope.Type);
                LocalStorage.Flush(LocalStorageScope.Type); // Durable BEFORE sending an order.
                _saved = encoded;
                return true;
            }
            catch (Exception ex)
            {
                _storageFault = true;
                _state.Halt();
                Print("HALT: risk-state persistence failed; entries disabled. {0}", ex.Message);
                return false;
            }
        }

        private bool Protected(Position p)
        {
            if (!p.StopLoss.HasValue || !p.TakeProfit.HasValue || !Numbers.Positive(p.EntryPrice) ||
                !Numbers.Positive(p.VolumeInUnits) || !Numbers.Positive(p.StopLoss.Value) ||
                !Numbers.Positive(p.TakeProfit.Value)) return false;
            return p.TradeType == TradeType.Buy
                ? p.StopLoss.Value < p.EntryPrice && p.TakeProfit.Value > p.EntryPrice
                : p.StopLoss.Value > p.EntryPrice && p.TakeProfit.Value < p.EntryPrice;
        }

        private bool RefreshSafety()
        {
            if (!DemoAccount() || !_ready) return false;
            _state.Observe(UtcNow, Account.Equity, _settings);
            var owned = OwnedPositions();
            if (owned.Length > 1 || owned.Any(p => !Protected(p)) || OwnedPending().Length > 0) _state.Halt();
            if (!SaveState()) _state.Halt();
            if (_state.DailyHalted || _state.PermanentlyHalted)
            {
                FlattenOwned();
                if (Positions.Count == 0 && PendingOrders.Count == 0)
                    _state.RollDayWhenFlat(UtcNow, Account.Equity);
                SaveState();
            }
            return !_storageFault && !_state.DailyHalted && !_state.PermanentlyHalted;
        }

        private void FlattenOwned()
        {
            // Do not Stop() on a failed close: ticks and the timer must keep retrying.
            if (!DemoAccount()) return;
            foreach (var order in OwnedPending())
            {
                try
                {
                    var r = CancelPendingOrder(order);
                    if (r == null || !r.IsSuccessful) Print("RETRY cancel {0}: {1}", order.Id, r == null ? "null result" : r.Error.ToString());
                }
                catch (Exception ex) { Print("RETRY cancel {0}: {1}", order.Id, ex.Message); }
            }
            foreach (var position in OwnedPositions())
            {
                try
                {
                    var r = ClosePosition(position);
                    if (r == null || !r.IsSuccessful) Print("RETRY close {0}: {1}", position.Id, r == null ? "null result" : r.Error.ToString());
                }
                catch (Exception ex) { Print("RETRY close {0}: {1}", position.Id, ex.Message); }
            }
        }

        protected override void OnTick() => RefreshSafety();
        protected override void OnTimer() => RefreshSafety();

        protected override void OnBarClosed()
        {
            if (!RefreshSafety() || Bars.Count < WarmupBars) return;
            // OnBarClosed omits the live bar: index 0 is the latest CLOSED bar.
            var bar = Bars.OpenTimes.Last(0);
            var age = UtcNow - bar.AddMinutes(15);
            if (age < TimeSpan.Zero || age > TimeSpan.FromMinutes(2)) { Print("SKIP: stale bar."); return; }
            if (bar.Ticks <= _state.LastAttemptBarTicks) return;
            var frame = new SignalFrame {
                Close = Bars.ClosePrices.Last(0), Low = Bars.LowPrices.Last(0), High = Bars.HighPrices.Last(0),
                PreviousLow = Bars.LowPrices.Last(1), PreviousHigh = Bars.HighPrices.Last(1),
                Fast = _fast.Result.Last(0), PreviousFast = _fast.Result.Last(1),
                Slow = _slow.Result.Last(0), PreviousSlow = _slow.Result.Last(1),
                Rsi = _rsi.Result.Last(0), K = _stochastic.PercentK.Last(0), D = _stochastic.PercentD.Last(0),
                PreviousK = _stochastic.PercentK.Last(1), PreviousD = _stochastic.PercentD.Last(1), Atr = _atr.Result.Last(0)
            };
            var signal = PullbackSignal.Evaluate(frame);
            if (signal == Signal.None) return;
            // Consume the signal before broker calls, including rejected/ambiguous submissions.
            _state.LastAttemptBarTicks = bar.Ticks;
            if (!SaveState()) { RefreshSafety(); return; }
            if (Positions.Count > 0 || PendingOrders.Count > 0) { Print("SKIP: account already has exposure/orders."); return; }
            TryEnter(signal == Signal.Buy ? TradeType.Buy : TradeType.Sell, frame.Atr);
        }

        private double MinimumPips(double value, double entry)
        {
            if (!Numbers.Finite(value) || value < 0) return double.NaN;
            if (Symbol.MinDistanceType == SymbolMinDistanceType.Pips) return value;
            if (Symbol.MinDistanceType == SymbolMinDistanceType.Percentage) return entry * value / 100 / Symbol.PipSize;
            return double.NaN;
        }

        private void TryEnter(TradeType side, double atr)
        {
            if (!Numbers.Positive(Symbol.Bid) || !Numbers.Positive(Symbol.Ask) || Symbol.Ask < Symbol.Bid ||
                !Numbers.Positive(Symbol.PipSize) || !Numbers.Positive(atr)) { Print("SKIP: invalid quote/ATR."); return; }
            double spread = (Symbol.Ask - Symbol.Bid) / Symbol.PipSize;
            if (!Numbers.Finite(spread) || spread > MaxSpreadPips || spread * Symbol.PipSize / atr > MaxSpreadAtrRatio)
            { Print("SKIP: spread."); return; }
            double sl = 1.5 * atr / Symbol.PipSize, tp = 2 * sl;
            double entry = side == TradeType.Buy ? Symbol.Ask : Symbol.Bid;
            double minSl = MinimumPips(Symbol.MinStopLossDistance, entry), minTp = MinimumPips(Symbol.MinTakeProfitDistance, entry);
            if (!Numbers.Positive(sl) || !Numbers.Positive(tp) || !Numbers.Finite(minSl) || !Numbers.Finite(minTp) || sl < minSl || tp < minTp)
            { Print("SKIP: broker protection distances."); return; }
            double budget = _state.Budget(Account.Equity, _settings);
            double raw = PositionSizing.Size(budget, sl, spread, SlippagePips, Symbol.PipValue, FeePerLot,
                Symbol.LotSize, Symbol.VolumeInUnitsMin, Symbol.VolumeInUnitsMax, Symbol.VolumeInUnitsStep);
            if (!Numbers.Positive(raw)) { Print("SKIP: risk budget / minimum volume."); return; }
            double volume = Symbol.NormalizeVolumeInUnits(raw, RoundingMode.Down);
            if (!Numbers.Positive(volume) || volume > raw || volume < Symbol.VolumeInUnitsMin || volume > Symbol.VolumeInUnitsMax)
            { Print("SKIP: invalid normalized volume."); return; }
            double estimated = Symbol.AmountRisked(volume, sl + spread + SlippagePips) + FeePerLot * volume / Symbol.LotSize;
            double margin = Symbol.GetEstimatedMargin(side, volume);
            if (!Numbers.Positive(estimated) || estimated > budget || !Numbers.Positive(margin) ||
                !Numbers.Positive(Account.FreeMargin) || margin > Account.FreeMargin * 0.8)
            { Print("SKIP: API risk estimate / margin."); return; }
            if (!RefreshSafety() || !DemoAccount() || Positions.Count != 0 || PendingOrders.Count != 0 ||
                estimated > _state.Budget(Account.Equity, _settings)) return;

            try
            {
                var result = ExecuteMarketOrder(side, SymbolName, volume, OrderLabel, sl, tp);
                if (result == null || !result.IsSuccessful || result.Position == null)
                {
                    _state.Halt();
                    Print("HALT: rejected/unknown order result: {0}", result == null ? "null" : result.Error.ToString());
                }
                else
                {
                    var p = result.Position;
                    double fillRisk = Protected(p)
                        ? Symbol.AmountRisked(p.VolumeInUnits, Math.Abs(p.EntryPrice - p.StopLoss.Value) / Symbol.PipSize + spread + SlippagePips)
                            + FeePerLot * p.VolumeInUnits / Symbol.LotSize
                        : double.NaN;
                    if (!Numbers.Positive(fillRisk) || fillRisk > budget)
                    { _state.Halt(); Print("HALT: filled risk/protection differs from authorized budget."); }
                    Print("FILL: id={0}; units={1}; estimated risk={2}; budget={3}", p.Id, p.VolumeInUnits, fillRisk, budget);
                }
            }
            catch (Exception ex)
            { _state.Halt(); Print("HALT: ambiguous submission; never retry this bar. {0}", ex.Message); }
            RefreshSafety();
        }

        protected override void OnException(Exception exception)
        {
            if (!DemoAccount()) return;
            Print("HALT: unhandled exception. {0}", exception.Message);
            if (_state == null) { Stop(); return; }
            _state.Halt();
            SaveState();
            // Keep the retry loop alive when initialization reached a managed state.
            _ready = true;
            Timer.Start(TimeSpan.FromSeconds(1));
            FlattenOwned();
        }

        protected override void OnStop()
        {
            if (!Account.IsLive && _state != null)
            {
                SaveState();
                if (_state.DailyHalted || _state.PermanentlyHalted) FlattenOwned();
            }
        }
    }
}
