namespace Transport.Core.Network;

/// <summary>The tracks of one line, as pieces in any order. Finds the way along them through a list of stops.</summary>
public sealed class TrackGraph
{
    const double StepM = 25;
    /// <summary>How much further than the nearest track another track may be and still be the one used. The next is tried only when no way was found.</summary>
    static readonly double[] OtherTrackM = [100, 200, 400];
    /// <summary>Metres of path that one metre along the track from the best place at a stop is worth. High, so that no curve pays for stopping short.</summary>
    const double OffStopCost = 5;
    /// <summary>What turning round costs, in metres: a train does it only where going on is much longer.</summary>
    const double TurnCostM = 2000;

    readonly List<LatLon> nodes = [];
    // Every piece of track is two steps, one each way. After them comes one step per node with no length: "starts here".
    readonly List<(int From, int To, double Metres)> steps = [];
    readonly List<List<int>> leaving = [], arriving = [];

    public TrackGraph(IEnumerable<IReadOnlyList<LatLon>> pieces)
    {
        var known = new Dictionary<(long, long), int>();
        int Node(LatLon p)
        {
            // Pieces join where they share a point, which OpenStreetMap gives to 7 decimals.
            var key = ((long)Math.Round(p.Lat * 1e7), (long)Math.Round(p.Lon * 1e7));
            if (known.TryGetValue(key, out var node)) return node;
            nodes.Add(p);
            leaving.Add([]);
            arriving.Add([]);
            return known[key] = nodes.Count - 1;
        }
        void Step(int from, int to, double metres)
        {
            leaving[from].Add(steps.Count);
            arriving[to].Add(steps.Count);
            steps.Add((from, to, metres));
        }
        foreach (var piece in pieces)
            for (var i = 1; i < piece.Count; i++)
            {
                var length = Geo.Metres(piece[i - 1], piece[i]);
                var parts = Math.Max(1, (int)Math.Ceiling(length / StepM));
                var from = Node(piece[i - 1]);
                for (var part = 1; part <= parts; part++)
                {
                    var to = Node(part == parts ? piece[i] : Geo.Between(piece[i - 1], piece[i], (double)part / parts));
                    if (to == from) continue;
                    Step(from, to, length / parts);
                    Step(to, from, length / parts);
                    from = to;
                }
            }
    }

    /// <summary>How far it is from here to the nearest track.</summary>
    public double OffM(LatLon place) => nodes.Count == 0 ? double.PositiveInfinity : nodes.Min(n => Geo.Metres(n, place));

    /// <summary>
    /// The shortest way through all stops in order. A train cannot turn back or round a corner sharper than a right angle; a boat may reverse.
    /// Null when a stop is further than withinM from the tracks, or there is no such way. turnsAt: the stops, by their place in the list, where a train may
    /// leave the way it came. accept: a way it refuses is as good as none, and tracks farther from the stops are tried.
    /// </summary>
    public Fit? Path(IReadOnlyList<LatLon> stops, double withinM, bool mayReverse = false, IReadOnlySet<int>? turnsAt = null, Func<Fit, bool>? accept = null) =>
        OtherTrackM.Select(allowance => Path(stops, withinM, allowance, mayReverse, turnsAt)).FirstOrDefault(p => p is not null && accept?.Invoke(p) != false);

    Fit? Path(IReadOnlyList<LatLon> stops, double withinM, double otherTrackM, bool mayReverse, IReadOnlySet<int>? turnsAt)
    {
        // Every way of arriving at a track point near a stop is a possible stopping place.
        var cost = new Dictionary<int, double>();
        var legs = new List<Dictionary<int, int>>();
        // By stop: the step it came in on, for each "starts here" that stands for turning round there.
        var turned = new Dictionary<int, Dictionary<int, int>>();
        for (var i = 0; i < stops.Count; i++)
        {
            var near = Enumerable.Range(0, nodes.Count).Select(n => (Node: n, Offset: Geo.Metres(nodes[n], stops[i]))).Where(n => n.Offset <= withinM).ToList();
            if (near.Count == 0) return null;
            var nearest = near.Min(n => n.Offset);
            near.RemoveAll(n => n.Offset > nearest + otherTrackM);
            double Off(double offset) => OffStopCost * Math.Sqrt(offset * offset - nearest * nearest);

            if (i == 0)
            {
                cost = near.ToDictionary(n => steps.Count + n.Node, n => Off(n.Offset));
                continue;
            }
            var places = near.SelectMany(n => arriving[n.Node].Select(s => (Step: s, n.Offset))).ToList();
            var reached = Spread(cost, places.Select(p => p.Step).ToHashSet(), mayReverse, legs);
            cost = places.Where(p => reached.ContainsKey(p.Step)).ToDictionary(p => p.Step, p => reached[p.Step] + Off(p.Offset));
            if (cost.Count == 0) return null;
            if (turnsAt?.Contains(i) != true || i == stops.Count - 1) continue;
            turned[i] = [];
            foreach (var (step, value) in cost.OrderBy(c => c.Value).ToList())
                if (turned[i].TryAdd(steps.Count + End(step), step)) cost.Add(steps.Count + End(step), value + TurnCostM);
        }

        var at = cost.MinBy(c => c.Value).Key;
        var way = new List<int> { at };
        var stopAt = new int[stops.Count];
        for (var leg = legs.Count - 1; leg >= 0; leg--)
        {
            stopAt[leg + 1] = way.Count - 1;
            while (legs[leg][at] is var from && from != at) way.Add(at = from);
            if (turned.TryGetValue(leg, out var cameIn) && cameIn.TryGetValue(at, out var last)) way[^1] = at = last;
        }
        stopAt[0] = way.Count - 1;
        way.Reverse();

        var shape = way.Select(s => nodes[End(s)]).ToList();
        var along = new double[shape.Count];
        for (var i = 1; i < along.Length; i++) along[i] = along[i - 1] + Geo.Metres(shape[i - 1], shape[i]);
        var stopPlaces = stopAt.Select(s => way.Count - 1 - s).ToList();
        return new(shape, stopPlaces.Select(p => along[p]).ToList(), stopPlaces.Select((p, i) => Geo.Metres(shape[p], stops[i])).Max());
    }

    int End(int step) => step < steps.Count ? steps[step].To : step - steps.Count;

    bool CanFollow(int step, int next) =>
        step >= steps.Count || !Geo.TurnsBack(nodes[steps[step].From], nodes[steps[step].To], nodes[steps[next].To]);

    /// <summary>Shortest distances from all starting steps at once. Records which step each was reached from; a starting step from itself.</summary>
    Dictionary<int, double> Spread(Dictionary<int, double> starts, HashSet<int> targets, bool mayReverse, List<Dictionary<int, int>> legs)
    {
        var done = new Dictionary<int, double>();
        var from = new Dictionary<int, int>();
        var queue = new PriorityQueue<(int Step, int From), double>();
        foreach (var (step, value) in starts) queue.Enqueue((step, step), value);
        var left = targets.Count;
        while (left > 0 && queue.TryDequeue(out var next, out var value))
        {
            if (!done.TryAdd(next.Step, value)) continue;
            from[next.Step] = next.From;
            if (targets.Contains(next.Step)) left--;
            foreach (var step in leaving[End(next.Step)])
                if (!done.ContainsKey(step) && (mayReverse || CanFollow(next.Step, step))) queue.Enqueue((step, next.Step), value + steps[step].Metres);
        }
        legs.Add(from);
        return done;
    }
}
