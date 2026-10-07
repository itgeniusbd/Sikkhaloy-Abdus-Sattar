namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>One class/section's weekly need for a subject (Count lessons, taught by TeacherId; 0 = no teacher).</summary>
internal sealed class SolverLesson
{
    public int Target { get; init; }
    public int SubjectId { get; init; }
    public int TeacherId { get; init; }
    public int Count { get; init; }
}

/// <summary>A cell fixed by the user ("Sunday 2nd period Class 6 = English"). Counts toward the subject's weekly total.</summary>
internal sealed class SolverPin
{
    public int Target { get; init; }
    public int Day { get; init; }
    public int Period { get; init; }
    public int SubjectId { get; init; }
    public int TeacherId { get; init; }
}

internal sealed class SolverInput
{
    public int Targets { get; init; }
    public int Days { get; init; }
    /// <summary>Teaching periods per day (breaks excluded).</summary>
    public int Periods { get; init; }
    public List<SolverLesson> Lessons { get; init; } = [];
    public List<SolverPin> Pins { get; init; } = [];
    /// <summary>Teacher already busy at (day, period) in another saved routine.</summary>
    public HashSet<(int Teacher, int Day, int Period)> Busy { get; init; } = [];
    public int Seed { get; init; }
    public int Budget { get; init; } = 20000;
}

internal sealed class SolverResult
{
    /// <summary>[target][day * periods + period] = subject id (0 = free period).</summary>
    public int[][] Subject { get; init; } = [];
    public int[][] Teacher { get; init; } = [];
    /// <summary>Lessons that could not be placed without a teacher clash: (target, subject, missing count).</summary>
    public List<(int Target, int SubjectId, int Missing)> Unplaced { get; } = [];
    /// <summary>0 = one lesson of a subject per day where possible, 1 = relaxed, 2 = greedy fallback.</summary>
    public int Level { get; set; }
    public string? PinError { get; set; }
}

/// <summary>
/// Deterministic class-routine solver (no LLM). Hard rules: a teacher is never in two places at the same period
/// (including periods already used in other saved routines), a class/section has one subject per period, and each
/// subject gets its weekly count. Soft rules: spread a subject over the week, avoid the same subject in back-to-back
/// periods, balance the days. Backtracking search with MRV ordering and a step budget; same input (and seed) gives
/// the same routine.
/// </summary>
internal static class RoutineSolver
{
    public static SolverResult Solve(SolverInput input)
    {
        for (var level = 0; level <= 1; level++)
        {
            var r = new Search(input, level, backtrack: true).Run();
            if (r.PinError is not null || r.Unplaced.Count == 0)
                return r;
        }
        return new Search(input, 2, backtrack: false).Run();
    }

    private sealed class Unit
    {
        public int Target;
        public int SubjectId;
        public int Teacher; // index into teacher table, -1 = none
        public int TeacherId;
        public int Remaining;
        public int MaxPerDay;
        public int[] DayCount = [];
        public int Order;
    }

    private sealed class Search
    {
        private readonly SolverInput _in;
        private readonly int _level;
        private readonly bool _backtrack;
        private readonly int _slots;
        private readonly int[][] _subject;
        private readonly int[][] _teacher;
        private readonly bool[][] _busy; // [teacherIndex][slot]
        private readonly int[][] _filledPerDay; // [target][day]
        private readonly List<Unit> _units = [];
        private readonly int[] _teacherRemaining;
        private readonly bool[][] _pinned;
        private readonly HashSet<Unit> _stuck = [];
        private int _steps;
        private bool _aborted;

        public Search(SolverInput input, int level, bool backtrack)
        {
            _in = input;
            _level = level;
            _backtrack = backtrack;
            _slots = input.Days * input.Periods;
            _subject = Enumerable.Range(0, input.Targets).Select(_ => new int[_slots]).ToArray();
            _teacher = Enumerable.Range(0, input.Targets).Select(_ => new int[_slots]).ToArray();
            _filledPerDay = Enumerable.Range(0, input.Targets).Select(_ => new int[input.Days]).ToArray();
            _pinned = Enumerable.Range(0, input.Targets).Select(_ => new bool[_slots]).ToArray();

            var teacherIds = input.Lessons.Select(l => l.TeacherId).Concat(input.Pins.Select(p => p.TeacherId))
                .Where(id => id > 0).Distinct().Order().ToList();
            var index = teacherIds.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
            _busy = teacherIds.Select(_ => new bool[_slots]).ToArray();
            foreach (var (t, d, p) in input.Busy)
            {
                if (index.TryGetValue(t, out var ti) && d >= 0 && d < input.Days && p >= 0 && p < input.Periods)
                    _busy[ti][d * input.Periods + p] = true;
            }

            _teacherRemaining = new int[teacherIds.Count];
            var order = 0;
            foreach (var l in input.Lessons.Where(l => l.Count > 0))
            {
                _units.Add(new Unit
                {
                    Target = l.Target,
                    SubjectId = l.SubjectId,
                    TeacherId = l.TeacherId,
                    Teacher = l.TeacherId > 0 ? index[l.TeacherId] : -1,
                    Remaining = l.Count,
                    MaxPerDay = level switch
                    {
                        0 => Math.Max(1, (l.Count + input.Days - 1) / input.Days),
                        1 => Math.Max(1, (l.Count + input.Days - 1) / input.Days) + 1,
                        _ => int.MaxValue
                    },
                    DayCount = new int[input.Days],
                    Order = order++
                });
                if (l.TeacherId > 0)
                    _teacherRemaining[index[l.TeacherId]] += l.Count;
            }

            foreach (var pin in input.Pins)
            {
                var unit = _units.FirstOrDefault(u => u.Target == pin.Target && u.SubjectId == pin.SubjectId);
                var slot = pin.Day * input.Periods + pin.Period;
                if (_subject[pin.Target][slot] != 0)
                {
                    PinError = "একই পিরিয়ডে দুটি নির্দিষ্ট বিষয় দেওয়া হয়েছে।";
                    return;
                }
                var ti = pin.TeacherId > 0 && index.TryGetValue(pin.TeacherId, out var x) ? x : -1;
                if (ti >= 0 && _busy[ti][slot])
                {
                    PinError = "নির্দিষ্ট করা পিরিয়ডে শিক্ষক অন্য শ্রেণিতে ব্যস্ত।";
                    return;
                }
                if (unit is not null && unit.Teacher >= 0 && unit.Remaining > 0)
                    _teacherRemaining[unit.Teacher]--;
                _subject[pin.Target][slot] = pin.SubjectId;
                _pinned[pin.Target][slot] = true;
                _teacher[pin.Target][slot] = pin.TeacherId;
                _filledPerDay[pin.Target][pin.Day]++;
                if (ti >= 0)
                    _busy[ti][slot] = true;
                if (unit is not null)
                {
                    unit.Remaining = Math.Max(0, unit.Remaining - 1);
                    unit.DayCount[pin.Day]++;
                }
            }
        }

        private string? PinError { get; set; }

        public SolverResult Run()
        {
            var result = new SolverResult { Subject = _subject, Teacher = _teacher, Level = _level, PinError = PinError };
            if (PinError is not null)
                return result;
            if (_backtrack)
            {
                if (!Dfs() || _aborted)
                {
                    foreach (var u in _units.Where(u => u.Remaining > 0))
                        result.Unplaced.Add((u.Target, u.SubjectId, u.Remaining));
                }
                return result;
            }
            Greedy(result);
            return result;
        }

        private bool Feasible(Unit u, int slot)
        {
            if (_subject[u.Target][slot] != 0)
                return false;
            if (u.Teacher >= 0 && _busy[u.Teacher][slot])
                return false;
            return u.DayCount[slot / _in.Periods] < u.MaxPerDay;
        }

        private int Score(Unit u, int slot)
        {
            var p = _in.Periods;
            var d = slot / p;
            var period = slot % p;
            var score = u.DayCount[d] * 100 + _filledPerDay[u.Target][d] * 3;
            if (period > 0 && _subject[u.Target][slot - 1] == u.SubjectId)
                score += 25;
            if (period < p - 1 && _subject[u.Target][slot + 1] == u.SubjectId)
                score += 25;
            score += (slot * 7 + _in.Seed * 13 + u.Order * 3) % 11;
            return score;
        }

        private List<int> Candidates(Unit u)
        {
            var list = new List<int>();
            for (var s = 0; s < _slots; s++)
            {
                if (Feasible(u, s))
                    list.Add(s);
            }
            return list;
        }

        private (Unit? Unit, List<int> Slots) PickUnit()
        {
            Unit? best = null;
            List<int>? bestSlots = null;
            foreach (var u in _units)
            {
                if (u.Remaining <= 0 || _stuck.Contains(u))
                    continue;
                var c = Candidates(u);
                if (best is null || c.Count < bestSlots!.Count
                    || (c.Count == bestSlots.Count && TeacherLoad(u) > TeacherLoad(best))
                    || (c.Count == bestSlots.Count && TeacherLoad(u) == TeacherLoad(best) && u.Remaining > best.Remaining))
                {
                    best = u;
                    bestSlots = c;
                    if (c.Count == 0)
                        break;
                }
            }
            return (best, bestSlots ?? []);
        }

        private int TeacherLoad(Unit u) => u.Teacher >= 0 ? _teacherRemaining[u.Teacher] : 0;

        private void Place(Unit u, int slot)
        {
            if (u.Teacher >= 0)
                _teacherRemaining[u.Teacher]--;
            _subject[u.Target][slot] = u.SubjectId;
            _teacher[u.Target][slot] = u.TeacherId;
            _filledPerDay[u.Target][slot / _in.Periods]++;
            u.DayCount[slot / _in.Periods]++;
            u.Remaining--;
            if (u.Teacher >= 0)
                _busy[u.Teacher][slot] = true;
        }

        private void Unplace(Unit u, int slot)
        {
            if (u.Teacher >= 0)
                _teacherRemaining[u.Teacher]++;
            _subject[u.Target][slot] = 0;
            _teacher[u.Target][slot] = 0;
            _filledPerDay[u.Target][slot / _in.Periods]--;
            u.DayCount[slot / _in.Periods]--;
            u.Remaining++;
            if (u.Teacher >= 0)
                _busy[u.Teacher][slot] = false;
        }

        private bool Dfs()
        {
            if (++_steps > _in.Budget)
            {
                _aborted = true;
                return false;
            }
            var (u, slots) = PickUnit();
            if (u is null)
                return true;
            if (slots.Count == 0)
                return false;
            foreach (var slot in slots.OrderBy(s => Score(u, s)).ThenBy(s => s))
            {
                Place(u, slot);
                if (Dfs())
                    return true;
                Unplace(u, slot);
                if (_aborted)
                    return false;
            }
            return false;
        }

        private void Greedy(SolverResult result)
        {
            while (true)
            {
                var (u, slots) = PickUnit();
                if (u is null)
                    break;
                if (slots.Count == 0)
                {
                    _stuck.Add(u);
                    continue;
                }
                Place(u, slots.OrderBy(s => Score(u, s)).ThenBy(s => s).First());
            }
            Repair();
            foreach (var u in _units.Where(u => u.Remaining > 0))
                result.Unplaced.Add((u.Target, u.SubjectId, u.Remaining));
        }

        /// <summary>
        /// Places leftover lessons by a swap inside the same class: lesson B moves from slot x to the free slot e
        /// (B's teacher free at e) and the stuck lesson takes x (its teacher free at x). Pinned cells never move.
        /// </summary>
        private void Repair()
        {
            foreach (var u in _units.Where(u => u.Remaining > 0).ToList())
            {
                while (u.Remaining > 0 && TrySwapIn(u))
                {
                }
            }
        }

        private bool TrySwapIn(Unit u)
        {
            var t = u.Target;
            for (var e = 0; e < _slots; e++)
            {
                if (_subject[t][e] != 0)
                    continue;
                if (Feasible(u, e))
                {
                    Place(u, e);
                    return true;
                }
                for (var x = 0; x < _slots; x++)
                {
                    if (x == e || _pinned[t][x] || _subject[t][x] == 0)
                        continue;
                    if (u.Teacher >= 0 && _busy[u.Teacher][x])
                        continue;
                    var other = _units.FirstOrDefault(o => o.Target == t && o.SubjectId == _subject[t][x]);
                    if (other is null || other == u || (other.Teacher >= 0 && _busy[other.Teacher][e]))
                        continue;
                    Unplace(other, x);
                    Place(other, e);
                    Place(u, x);
                    return true;
                }
            }
            return false;
        }
    }
}
