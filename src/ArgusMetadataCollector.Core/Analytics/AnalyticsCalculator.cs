using System.Globalization;
using System.Text.RegularExpressions;
using RMTecnologia.ArgusMetadataCollector.Core.Helpers;
using RMTecnologia.ArgusMetadataCollector.Core.Models;

namespace RMTecnologia.ArgusMetadataCollector.Core.Analytics;

/// <summary>Evento reduzido ao que o cálculo usa. <c>Data</c> e <c>Source</c> na ordem original.</summary>
public sealed record AnalyticsSample(int? CameraId, int? SessionId, DateTime TimeUtc, string Topic, PropertyOperation Operation,
    int? Device, string? ScenarioKey, string? EventType,
    IReadOnlyList<KeyValuePair<string, string?>> Source, IReadOnlyList<KeyValuePair<string, string?>> Data);

/// <summary>Acumula os eventos, em ordem de horário, e produz um <see cref="AnalyticsReport"/>.</summary>
/// <remarks>
/// <c>Initialized</c> repete o último estado na conexão: nunca conta como ocorrência, apenas encerra um estado que ficou aberto.
/// </remarks>
public sealed partial class AnalyticsCalculator
{
    private static readonly HashSet<string> StateItems = new(StringComparer.OrdinalIgnoreCase)
    {
        "active", "state", "isMotion", "isInside", "isTamper", "logicalState", "disruption", "lost", "alert"
    };

    private readonly DateTime _fromUtc;
    private readonly DateTime _toUtc;
    private readonly int _bucketHours;
    private readonly TimeSpan _maxSilence;
    private readonly Dictionary<string, Rule> _rules = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Rule> _currentByScenario = new(StringComparer.Ordinal);

    public AnalyticsCalculator(DateTime fromUtc, DateTime toUtc, int maxSilenceSeconds)
    {
        _fromUtc = fromUtc;
        _toUtc = toUtc;
        _bucketHours = toUtc - fromUtc <= TimeSpan.FromHours(48) ? 1 : 24;
        _maxSilence = TimeSpan.FromSeconds(maxSilenceSeconds);
    }

    [GeneratedRegex(@"^total(?<class>[A-Z]\w*)$")]
    private static partial Regex ClassTotal();

    [GeneratedRegex(@"[^\p{L}]+")]
    private static partial Regex NotLetters();

    public void Add(AnalyticsSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (sample.Operation == PropertyOperation.Deleted)
            return;
        if (sample.ScenarioKey is null)
            AddGeneric(sample);
        else
            AddScenario(sample);
    }

    public AnalyticsReport Build()
    {
        // Um Threshold recebido antes do primeiro evento com scenarioType ainda não tinha a que regra pertencer.
        foreach (var orphan in _rules.Values.Where(r => r.Scope is not null && r.ScenarioType is null).ToList())
        {
            var owner = _rules.Values.Where(r => r.Scope == orphan.Scope && r.ScenarioType is not null).MinBy(r => r.First);
            if (owner is null)
                continue;
            owner.Absorb(orphan);
            _rules.Remove(orphan.Id);
        }

        var rules = _rules.Values.Select(r => r.ToResult())
            .OrderBy(r => r.CameraId).ThenBy(r => r.ScenarioKey is null).ThenBy(r => r.Device)
            .ThenBy(r => int.TryParse(r.ScenarioKey, out var n) ? n : int.MaxValue)
            .ThenBy(r => r.Topic, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal)
            .ToList();
        var entries = rules.Where(r => r.Direction == CountingDirection.In).ToList();
        var exits = rules.Where(r => r.Direction == CountingDirection.Out).ToList();
        var flow = entries.Count > 0 && exits.Count > 0
            ? new AnalyticsFlow(entries.Sum(r => r.Value), exits.Sum(r => r.Value), entries.Sum(r => r.Value) - exits.Sum(r => r.Value))
            : null;
        return new AnalyticsReport(_fromUtc, _toUtc, _bucketHours, flow, rules);
    }

    /// <summary>Reconhece IN/ENTRADA e OUT/SAÍDA como palavra isolada no nome da regra (ex.: "Portaria IN").</summary>
    public static CountingDirection DirectionOf(string? name)
    {
        var words = NotLetters().Split(name ?? string.Empty).Select(w => w.ToUpperInvariant()).ToHashSet();
        var isIn = words.Overlaps(new[] { "IN", "ENTRADA", "ENTRADAS" });
        var isOut = words.Overlaps(new[] { "OUT", "SAIDA", "SAÍDA", "SAIDAS", "SAÍDAS" });
        return isIn == isOut ? CountingDirection.None : isIn ? CountingDirection.In : CountingDirection.Out;
    }

    private void AddScenario(AnalyticsSample s)
    {
        var scope = $"{s.CameraId}|{s.Device}|{s.ScenarioKey}";
        var type = NullIfEmpty(Value(s.Data, ScenarioTypes.ItemName));
        if (type is not null || !_currentByScenario.TryGetValue(scope, out var rule))
        {
            var name = type is null ? null : NullIfEmpty(Value(s.Data, "scenario"));
            var kind = ScenarioTypes.IsCounting(type) ? AnalyticsRuleKind.Counting
                : ScenarioTypes.IsOccupancy(type) ? AnalyticsRuleKind.Occupancy
                : StateOf(s.Data) is not null ? AnalyticsRuleKind.State : AnalyticsRuleKind.Event;
            var topic = string.IsNullOrEmpty(s.EventType) || !s.Topic.EndsWith(s.EventType, StringComparison.OrdinalIgnoreCase)
                ? s.Topic : s.Topic[..^s.EventType.Length];
            var id = $"{scope}|{type}|{name}";
            if (!_rules.TryGetValue(id, out rule))
                _rules[id] = rule = new Rule(this, id, kind, topic) { CameraId = s.CameraId, Device = s.Device, ScenarioKey = s.ScenarioKey, Scope = scope, Name = name, ScenarioType = type };
            _currentByScenario[scope] = rule;
        }
        rule.Seen(s.TimeUtc);
        if (string.Equals(s.EventType, ScenarioTypes.PassthroughEvent, StringComparison.OrdinalIgnoreCase))
            return;

        var state = StateOf(s.Data);
        if (rule.Kind is AnalyticsRuleKind.Counting or AnalyticsRuleKind.Occupancy)
        {
            if (state is { } alert)
                rule.AddState(s, alert);
            else if (s.Operation != PropertyOperation.Initialized)
                AddCount(rule, s);
            return;
        }
        AddStateOrEvent(rule, s, state);
    }

    private static void AddCount(Rule rule, AnalyticsSample s)
    {
        var total = Number(Value(s.Data, "total"));
        if (string.Equals(s.EventType, "EventInterval", StringComparison.OrdinalIgnoreCase))
        {
            if (rule.Kind == AnalyticsRuleKind.Counting && total is { } sum && Time(Value(s.Data, "start")) is { } start && Time(Value(s.Data, "end")) is { } end)
                rule.AddInterval(start, end, sum, ClassTotals(s.Data));
            return;
        }
        if (total is not { } value || !string.IsNullOrEmpty(s.EventType))
            return;
        if (rule.Kind == AnalyticsRuleKind.Counting)
            rule.AddCrossing(s.TimeUtc, value, Time(Value(s.Data, "resetTime")), Value(s.Data, "reason"), ClassTotals(s.Data));
        else
            rule.AddOccupancy(s.TimeUtc, value, ClassTotals(s.Data));
    }

    private void AddGeneric(AnalyticsSample s)
    {
        var source = string.Join(", ", s.Source.Select(i => $"{i.Key}={i.Value}"));
        var id = $"{s.CameraId}|{s.Topic}|{source}";
        var state = StateOf(s.Data);
        if (!_rules.TryGetValue(id, out var rule))
            _rules[id] = rule = new Rule(this, id, state is null ? AnalyticsRuleKind.Event : AnalyticsRuleKind.State, s.Topic)
            {
                CameraId = s.CameraId, Name = NullIfEmpty(source)
            };
        rule.Seen(s.TimeUtc);
        AddStateOrEvent(rule, s, state);
    }

    private static void AddStateOrEvent(Rule rule, AnalyticsSample s, bool? state)
    {
        if (rule.Kind == AnalyticsRuleKind.State)
        {
            if (state is { } active)
                rule.AddState(s, active);
        }
        else if (s.Operation != PropertyOperation.Initialized)
            rule.AddOccurrence(s.TimeUtc);
    }

    private DateTime BucketOf(DateTime utc)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), BrazilTime.SaoPaulo);
        var start = _bucketHours == 24 ? local.Date : local.Date.AddHours(local.Hour);
        return utc - (local - start);
    }

    private static string? Value(IReadOnlyList<KeyValuePair<string, string?>> items, string name) =>
        items.FirstOrDefault(i => i.Key == name).Value;

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static long? Number(string? value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>A câmera envia o deslocamento sem dois-pontos ("-0300").</summary>
    private static DateTime? Time(string? value)
    {
        if (value is { Length: > 5 } && (value[^5] is '+' or '-'))
            value = value!.Insert(value.Length - 2, ":");
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time.UtcDateTime : null;
    }

    private static bool? StateOf(IReadOnlyList<KeyValuePair<string, string?>> data)
    {
        var raw = Value(data, "active") ?? data.FirstOrDefault(i => StateItems.Contains(i.Key)).Value;
        return raw?.Trim().ToLowerInvariant() switch
        {
            "1" or "true" => true,
            "0" or "false" => false,
            _ => null
        };
    }

    private static Dictionary<string, long> ClassTotals(IReadOnlyList<KeyValuePair<string, string?>> data)
    {
        var totals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in data)
            if (ClassTotal().Match(name) is { Success: true } match && Number(value) is { } n)
                totals[match.Groups["class"].Value] = n;
        return totals;
    }

    private sealed class Rule
    {
        private readonly AnalyticsCalculator _owner;
        private readonly SortedDictionary<DateTime, long> _buckets = new();
        private readonly Dictionary<string, long> _classes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<DateTime, (DateTime End, long Total, Dictionary<string, long> Classes)> _intervals = new();
        private readonly List<DateTime> _crossings = new();
        private Dictionary<string, long> _lastClasses = new(StringComparer.OrdinalIgnoreCase);
        private long _events;
        private long _value;
        private long? _lastTotal;
        private DateTime? _lastReset;
        private DateTime _lastCount;
        private DateTime? _countedFromReset;
        private long _withoutEvent;
        private long _unplaced;
        private long? _occupancy;
        private double _seconds;
        private DateTime? _activeSince;
        private int? _activeSession;
        private int _activations;
        private int _interrupted;
        private DateTime? _lastOccurrence;

        public Rule(AnalyticsCalculator owner, string id, AnalyticsRuleKind kind, string topic)
        {
            _owner = owner;
            Id = id;
            Kind = kind;
            Topic = topic;
        }

        public string Id { get; }
        public AnalyticsRuleKind Kind { get; }
        public string Topic { get; }
        public int? CameraId { get; init; }
        public int? Device { get; init; }
        public string? ScenarioKey { get; init; }
        public string? Scope { get; init; }
        public string? Name { get; init; }
        public string? ScenarioType { get; init; }
        public DateTime First { get; private set; }
        private DateTime Last { get; set; }

        public void Seen(DateTime time)
        {
            if (_events++ == 0)
                First = Last = time;
            // Sem eventos por mais que o silêncio máximo, não se sabe se a área continuou ocupada.
            if (_occupancy > 0 && time - Last is var gap && gap > TimeSpan.Zero)
            {
                if (gap <= _owner._maxSilence)
                    _seconds += gap.TotalSeconds;
                else
                {
                    _interrupted++;
                    _occupancy = null;
                }
            }
            Last = time;
        }

        public void AddCrossing(DateTime time, long total, DateTime? reset, string? reason, Dictionary<string, long> classes)
        {
            long delta;
            DateTime since;
            var fromZero = false;
            if (_lastTotal is not { } last)
            {
                // Só um acumulado zerado dentro do período pertence inteiro a ele; senão conta-se apenas o cruzamento recebido.
                fromZero = reset >= _owner._fromUtc;
                delta = fromZero ? total : Math.Min(total, 1);
                since = fromZero ? reset!.Value : time;
                _countedFromReset = fromZero ? reset : null;
            }
            else if (reset is not null && _lastReset is not null ? reset > _lastReset : total < last)
            {
                fromZero = true;
                delta = total;
                since = reset ?? _lastCount;
            }
            else if (reset < _lastReset || total <= last)
                return;
            else
            {
                delta = total - last;
                since = _lastCount;
            }

            foreach (var (name, current) in classes)
            {
                var change = fromZero ? current
                    : _lastTotal is null ? (string.Equals(reason, name, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                    : current - _lastClasses.GetValueOrDefault(name);
                if (change > 0)
                    _classes[name] = _classes.GetValueOrDefault(name) + change;
            }
            _lastTotal = total;
            _lastReset = reset;
            _lastCount = time;
            _lastClasses = classes;
            if (delta == 0)
                return;

            _value += delta;
            _crossings.Add(time);
            Increase(time, 1);
            var missed = delta - 1;
            _withoutEvent += missed;
            if (_owner.BucketOf(since) == _owner.BucketOf(time))
                Increase(time, missed);
            else
                _unplaced += missed;
        }

        public void AddInterval(DateTime start, DateTime end, long total, Dictionary<string, long> classes) =>
            _intervals[start] = (end, total, classes);

        public void AddOccupancy(DateTime time, long total, Dictionary<string, long> classes)
        {
            _occupancy = total;
            _value = Math.Max(_value, total);
            foreach (var (name, count) in classes)
                _classes[name] = Math.Max(_classes.GetValueOrDefault(name), count);
            var bucket = _owner.BucketOf(time);
            _buckets[bucket] = Math.Max(_buckets.GetValueOrDefault(bucket), total);
        }

        public void AddState(AnalyticsSample s, bool active)
        {
            var initialized = s.Operation == PropertyOperation.Initialized;
            if (active)
            {
                if (initialized || (_activeSince is not null && _activeSession == s.SessionId))
                    return;
                if (_activeSince is not null)
                    _interrupted++;
                _activations++;
                _activeSince = s.TimeUtc;
                _activeSession = s.SessionId;
                if (Kind == AnalyticsRuleKind.State)
                    Increase(s.TimeUtc, 1);
                return;
            }
            if (_activeSince is not { } since)
                return;
            if (_activeSession != s.SessionId)
                _interrupted++;
            else if (Kind == AnalyticsRuleKind.State)
                _seconds += (s.TimeUtc - since).TotalSeconds;
            _activeSince = null;
        }

        public void AddOccurrence(DateTime time)
        {
            if (_lastOccurrence == time)
                return;
            _lastOccurrence = time;
            _value++;
            Increase(time, 1);
        }

        public void Absorb(Rule other)
        {
            _events += other._events;
            _activations += other._activations;
            First = First < other.First ? First : other.First;
            Last = Last > other.Last ? Last : other.Last;
        }

        public AnalyticsRule ToResult()
        {
            var counting = Kind == AnalyticsRuleKind.Counting ? Counting() : null;
            var isState = Kind == AnalyticsRuleKind.State;
            return new AnalyticsRule
            {
                Id = Id, CameraId = CameraId, Device = Device, ScenarioKey = ScenarioKey, Name = Name, ScenarioType = ScenarioType, Topic = Topic, Kind = Kind,
                Direction = counting is null ? CountingDirection.None : DirectionOf(Name),
                Events = _events, FirstEventUtc = First, LastEventUtc = Last,
                Value = isState ? _activations : _value,
                Classes = _classes.Where(c => c.Value > 0).ToDictionary(c => c.Key, c => c.Value),
                Counting = counting,
                CurrentOccupancy = _occupancy,
                ActiveSeconds = isState || Kind == AnalyticsRuleKind.Occupancy ? _seconds : null,
                ActiveSinceUtc = isState ? _activeSince : null,
                Interrupted = isState || Kind == AnalyticsRuleKind.Occupancy ? _interrupted : 0,
                Alerts = Kind is AnalyticsRuleKind.Counting or AnalyticsRuleKind.Occupancy ? _activations : 0,
                Buckets = _buckets.Select(b => new AnalyticsBucket(b.Key, b.Value)).ToList()
            };
        }

        private CountingDetails Counting()
        {
            if (_lastTotal is null)
            {
                foreach (var (start, interval) in _intervals)
                {
                    _value += interval.Total;
                    Increase(start, interval.Total);
                    foreach (var (name, count) in interval.Classes)
                        _classes[name] = _classes.GetValueOrDefault(name) + count;
                }
                return new CountingDetails(_intervals.Count > 0 ? _intervals.Keys.Min() : First, _intervals.Count > 0, 0, 0, 0, 0);
            }
            var times = _crossings.OrderBy(t => t).ToList();
            var diverging = _intervals.Count(i => CountBefore(times, i.Value.End) - CountBefore(times, i.Key) != i.Value.Total);
            return new CountingDetails(_countedFromReset ?? First, false, _withoutEvent, _unplaced, _intervals.Count, diverging);
        }

        private static int CountBefore(List<DateTime> times, DateTime limit)
        {
            var index = times.BinarySearch(limit);
            if (index < 0)
                return ~index;
            while (index > 0 && times[index - 1] == limit)
                index--;
            return index;
        }

        private void Increase(DateTime time, long amount)
        {
            if (amount == 0)
                return;
            var bucket = _owner.BucketOf(time);
            _buckets[bucket] = _buckets.GetValueOrDefault(bucket) + amount;
        }
    }
}
