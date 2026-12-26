namespace Transport.Core.Network;

/// <summary>Joins the stops of one station or interchange by TfL's own codes: the parent, and the interchange (ICS) code. Never by name.</summary>
public static class StopGroups
{
    /// <summary>TfL gives a few places far apart the same codes, up to 14.8 km (2026-12-25). Real hubs are under 600 m.</summary>
    const double SamePlaceM = 700;

    public static IReadOnlyDictionary<string, string> Of(IEnumerable<SequenceStop> stops)
    {
        var all = stops.DistinctBy(s => s.Id).ToList();
        var joined = all.ToDictionary(s => s.Id, s => s.Id);
        string Root(string id)
        {
            while (joined[id] != id) id = joined[id] = joined[joined[id]];
            return id;
        }
        void Join(Func<SequenceStop, string?> code)
        {
            foreach (var sharing in all.Where(s => !string.IsNullOrEmpty(code(s))).GroupBy(code).Select(g => g.ToList()))
                for (var i = 1; i < sharing.Count; i++)
                    for (var j = 0; j < i; j++)
                        if (Geo.Metres(new(sharing[i].Lat, sharing[i].Lon), new(sharing[j].Lat, sharing[j].Lon)) <= SamePlaceM)
                            joined[Root(sharing[i].Id)] = Root(sharing[j].Id);
        }
        Join(s => s.ParentId);
        Join(s => s.IcsId);

        // Named by TfL's hub where there is one, else by the first of its stops.
        return all.GroupBy(s => Root(s.Id)).SelectMany(group =>
        {
            var name = group.Select(s => s.ParentId).Where(p => p?.StartsWith("HUB") == true).Order(StringComparer.Ordinal).FirstOrDefault()
                ?? group.Select(s => s.Id).Order(StringComparer.Ordinal).First();
            return group.Select(s => (s.Id, name));
        }).ToDictionary();
    }
}
