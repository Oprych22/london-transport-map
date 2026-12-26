using Transport.App.Network;
using Transport.Core;

namespace Transport.App.Recording;

public static class FeedSources
{
    const string Tfl = "https://api.tfl.gov.uk";
    const string TubeLines = "bakerloo,central,circle,district,hammersmith-city,jubilee,metropolitan,northern,piccadilly,victoria,waterloo-city";

    static Uri At(string path, string? tflKey) => new(Tfl + path + (tflKey is null ? "" : $"{(path.Contains('?') ? '&' : '?')}app_key={Uri.EscapeDataString(tflKey)}"));

    /// <summary>One line at one station of the Overground or the Elizabeth line: the answer does not say which line a train is of. "arrdep-mildmay-910GHGHI".</summary>
    public static FeedSource Station(string? tflKey, string lineId, string stopId) =>
        new($"arrdep-{lineId}-{stopId}", At($"/StopPoint/{Uri.EscapeDataString(stopId)}/ArrivalDepartures?lineIds={Uri.EscapeDataString(lineId)}", tflKey), TimeSpan.FromSeconds(60));

    /// <summary>Every line of the Overground and the Elizabeth line at every one of its stations, about 160, started evenly over the minute.</summary>
    public static IReadOnlyList<(FeedSource Source, Mode Mode, string LineId)> Stations(string? tflKey, NetworkStore network)
    {
        var calls = network.Routes.Where(r => r.Mode is Mode.Overground or Mode.Elizabeth).SelectMany(r => r.Stops.Select(s => (r.Mode, r.LineId, s.StopId))).Distinct().ToList();
        return calls.Select((c, i) => Station(tflKey, c.LineId, c.StopId) is var s ? (s with { StartAfter = s.Every * i / calls.Count }, c.Mode, c.LineId) : default).ToList();
    }

    public static IReadOnlyList<FeedSource> All(string? tflKey, string? bodsKey)
    {
        FeedSource FromTfl(string name, string path, int seconds) => new(name, At(path, tflKey), TimeSpan.FromSeconds(seconds));

        List<FeedSource> sources =
        [
            new("countdown", new Uri("https://countdown.api.tfl.gov.uk/interfaces/ura/instant_V1?ReturnList=StopCode2,StopID,LineID,LineName,DirectionID,VehicleID,TripID,RegistrationNumber,DestinationText,EstimatedTime,ExpireTime"), TimeSpan.FromSeconds(15)),
            FromTfl("unified-bus", "/Mode/bus/Arrivals?count=-1", 600),
            FromTfl("tube", "/Mode/tube/Arrivals?count=-1", 30),
            FromTfl("dlr", "/Mode/dlr/Arrivals?count=-1", 30),
            FromTfl("tram", "/Mode/tram/Arrivals?count=-1", 30),
            FromTfl("river-bus", "/Mode/river-bus/Arrivals?count=-1", 30),
            FromTfl("tube-by-line", $"/Line/{TubeLines}/Arrivals", 300),
            FromTfl("arrdep-liverpool-street-weaver", "/StopPoint/910GLIVST/ArrivalDepartures?lineIds=weaver", 60),
            FromTfl("arrdep-highbury-mildmay-windrush", "/StopPoint/910GHGHI/ArrivalDepartures?lineIds=mildmay,windrush", 60),
            FromTfl("arrdep-whitechapel-elizabeth", "/StopPoint/910GWCHAPEL/ArrivalDepartures?lineIds=elizabeth", 60),
            FromTfl("status", "/Line/Mode/tube,dlr,overground,elizabeth-line,tram,river-bus,cable-car/Status", 60),
        ];
        if (bodsKey is not null)
            sources.Add(new("bods", new Uri($"https://data.bus-data.dft.gov.uk/api/v1/datafeed/?operatorRef=TFLO&api_key={Uri.EscapeDataString(bodsKey)}"), TimeSpan.FromSeconds(10)));
        return sources;
    }
}
