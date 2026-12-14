// OFFLINE TEST DOUBLE ONLY. This is deliberately excluded from the real cBot project.
// Passing these tests does not establish cTrader API compatibility or trading performance.
using System;
using System.Collections.Generic;

namespace cAlgo.API
{
    public enum AccessRights { None }
    public enum RunningMode { RealTime, SilentBacktesting, Optimization }
    public enum TradeType { Buy, Sell }
    public enum RoundingMode { Down }
    public enum MovingAverageType { Simple, WilderSmoothing }
    public enum LocalStorageScope { Type }
    public enum SymbolMinDistanceType { Pips, Percentage }
    public static class TimeZones { public const string UTC = "UTC"; }
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class RobotAttribute : Attribute { public string TimeZone { get; set; } public AccessRights AccessRights { get; set; } }
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class ParameterAttribute : Attribute
    {
        public ParameterAttribute(string name) { }
        public object DefaultValue { get; set; }
        public double MinValue { get; set; }
        public double MaxValue { get; set; }
    }
    public sealed class TimeFrame
    {
        public static readonly TimeFrame Minute15 = new TimeFrame();
        public static readonly TimeFrame Minute5 = new TimeFrame();
    }
    public sealed class Asset { public string Name = "USD"; }
    public sealed class TestAccount
    {
        public bool IsLive;
        public double Equity = 10000, FreeMargin = 10000;
        public string BrokerName = "Fixture Broker";
        public long Number = 12345;
        public Asset Asset = new Asset();
    }
    public sealed class TestServer { public DateTime TimeInUtc = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc); }
    public sealed class TestTimer { public void Start(TimeSpan interval) { } }
    public sealed class DataSeries
    {
        public double[] Values = new double[602];
        public List<int> ReadIndices = new List<int>();
        public double Last(int i) { ReadIndices.Add(i); return Values[Values.Length - 1 - i]; }
        public void Tail(double current, double previous) { Values[Values.Length - 1] = current; Values[Values.Length - 2] = previous; }
    }
    public sealed class TimeSeries
    {
        public DateTime Latest;
        public DateTime Last(int i) => Latest.AddMinutes(-15 * i);
    }
    public sealed class Bars
    {
        public int Count = 602;
        public DataSeries ClosePrices = new DataSeries(), LowPrices = new DataSeries(), HighPrices = new DataSeries();
        public TimeSeries OpenTimes = new TimeSeries();
    }
    public sealed class Symbol
    {
        public double Bid = 3000, Ask = 3000.2, PipSize = 0.01, PipValue = 0.01, LotSize = 100;
        public double VolumeInUnitsMin = 1, VolumeInUnitsMax = 10000, VolumeInUnitsStep = 1;
        public double MinStopLossDistance, MinTakeProfitDistance;
        public SymbolMinDistanceType MinDistanceType = SymbolMinDistanceType.Pips;
        public double RiskFactor = 1, MarginPerUnit = 10, NormalizationFactor = 1;
        public double NormalizeVolumeInUnits(double v, RoundingMode m) => Math.Floor(v / VolumeInUnitsStep) * VolumeInUnitsStep * NormalizationFactor;
        public double AmountRisked(double volume, double pips) => volume * pips * PipValue * RiskFactor;
        public double GetEstimatedMargin(TradeType side, double volume) => volume * MarginPerUnit;
    }
    public sealed class Position
    {
        public long Id;
        public string Label, SymbolName;
        public TradeType TradeType;
        public double VolumeInUnits, EntryPrice;
        public double? StopLoss, TakeProfit;
    }
    public sealed class PendingOrder { public long Id; public string Label, SymbolName; }
    public sealed class TradeResult { public bool IsSuccessful; public Position Position; public string Error = "Fixture rejection"; }
    public sealed class LocalStorage
    {
        public readonly Dictionary<string, string> Disk = new Dictionary<string, string>();
        private readonly Dictionary<string, string> _buffer = new Dictionary<string, string>();
        public bool FailRead, FailWrite;
        public int Flushes;
        public void Reload(LocalStorageScope scope) { _buffer.Clear(); if (FailRead) throw new Exception("read failed"); }
        public string GetString(string key, LocalStorageScope scope) => Disk.ContainsKey(key) ? Disk[key] : null;
        public void SetString(string key, string value, LocalStorageScope scope) { _buffer[key] = value; }
        public void Flush(LocalStorageScope scope)
        {
            if (FailWrite) throw new Exception("flush failed");
            foreach (var pair in _buffer) Disk[pair.Key] = pair.Value;
            _buffer.Clear(); Flushes++;
        }
    }
    public class Robot
    {
        public TestAccount Account = new TestAccount();
        public TestServer Server = new TestServer();
        public Symbol Symbol = new Symbol();
        public string SymbolName = "XAUUSD";
        public TimeFrame TimeFrame = TimeFrame.Minute15;
        public RunningMode RunningMode = RunningMode.SilentBacktesting;
        public Bars Bars = new Bars();
        public LocalStorage LocalStorage = new LocalStorage();
        public TestTimer Timer = new TestTimer();
        public Indicators.IndicatorAccessor Indicators = new Indicators.IndicatorAccessor();
        public List<Position> Positions = new List<Position>();
        public List<PendingOrder> PendingOrders = new List<PendingOrder>();
        public List<string> Logs = new List<string>();
        public bool Stopped, RejectOrder, NullAfterFill, ThrowAfterFill, OmitStop;
        public double FillVolumeFactor = 1;
        public int Entries, CloseAttempts, CancelAttempts, RejectClosesRemaining, RejectCancelsRemaining;
        public int FlushesAtEntry;
        public void Stop() { Stopped = true; }
        public void Print(string message, params object[] values) { Logs.Add(string.Format(message, values)); }
        public TradeResult ExecuteMarketOrder(TradeType side, string symbol, double units, string label, double sl, double tp)
        {
            Entries++; FlushesAtEntry = LocalStorage.Flushes;
            if (RejectOrder) return new TradeResult();
            double entry = side == TradeType.Buy ? Symbol.Ask : Symbol.Bid;
            var p = new Position { Id = Entries, TradeType = side, SymbolName = symbol, Label = label,
                VolumeInUnits = units * FillVolumeFactor, EntryPrice = entry,
                StopLoss = OmitStop ? (double?)null : entry + (side == TradeType.Buy ? -sl : sl) * Symbol.PipSize,
                TakeProfit = entry + (side == TradeType.Buy ? tp : -tp) * Symbol.PipSize };
            Positions.Add(p);
            if (ThrowAfterFill) throw new Exception("timeout after fill");
            return NullAfterFill ? null : new TradeResult { IsSuccessful = true, Position = p };
        }
        public TradeResult ClosePosition(Position p)
        {
            CloseAttempts++;
            if (RejectClosesRemaining-- > 0) return new TradeResult();
            Positions.Remove(p); return new TradeResult { IsSuccessful = true };
        }
        public TradeResult CancelPendingOrder(PendingOrder p)
        {
            CancelAttempts++;
            if (RejectCancelsRemaining-- > 0) return new TradeResult();
            PendingOrders.Remove(p); return new TradeResult { IsSuccessful = true };
        }
        protected virtual void OnStart() { }
        protected virtual void OnTick() { }
        protected virtual void OnTimer() { }
        protected virtual void OnBarClosed() { }
        protected virtual void OnStop() { }
        protected virtual void OnException(Exception ex) { }
    }
}
namespace cAlgo.API.Indicators
{
    public sealed class ExponentialMovingAverage { public cAlgo.API.DataSeries Result = new cAlgo.API.DataSeries(); }
    public sealed class RelativeStrengthIndex { public cAlgo.API.DataSeries Result = new cAlgo.API.DataSeries(); }
    public sealed class StochasticOscillator { public cAlgo.API.DataSeries PercentK = new cAlgo.API.DataSeries(), PercentD = new cAlgo.API.DataSeries(); }
    public sealed class AverageTrueRange { public cAlgo.API.DataSeries Result = new cAlgo.API.DataSeries(); }
    public sealed class IndicatorAccessor
    {
        public ExponentialMovingAverage Fast = new ExponentialMovingAverage(), Slow = new ExponentialMovingAverage();
        public RelativeStrengthIndex Rsi = new RelativeStrengthIndex();
        public StochasticOscillator Stoch = new StochasticOscillator();
        public AverageTrueRange Atr = new AverageTrueRange();
        public ExponentialMovingAverage ExponentialMovingAverage(cAlgo.API.DataSeries d, int period) => period == 50 ? Fast : Slow;
        public RelativeStrengthIndex RelativeStrengthIndex(cAlgo.API.DataSeries d, int period) => Rsi;
        public StochasticOscillator StochasticOscillator(int k, int slowing, int d, cAlgo.API.MovingAverageType ma) => Stoch;
        public AverageTrueRange AverageTrueRange(int period, cAlgo.API.MovingAverageType ma) => Atr;
    }
}
