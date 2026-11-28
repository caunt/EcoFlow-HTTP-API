using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace EcoFlow.Mqtt.Api.History;

// What a history request asks for: ?from=&to=&fields=a,b&flat. Times are Unix milliseconds, or milliseconds relative to
// now when they are not positive, so from=-3600000 is the last hour.
internal sealed record HistoryQuery(DateTimeOffset? From, DateTimeOffset? To, ImmutableArray<string> Fields, bool IsFlat)
{
    private const long MaximumUnixTimeMilliseconds = 253_402_300_799_999;

    public static bool TryParse(IQueryCollection query, DateTimeOffset now, [NotNullWhen(true)] out HistoryQuery? historyQuery)
    {
        string[] fields = query[key: "fields"].ToString()
            .Split(separator: ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        bool hasValidTimes = TryParseTime(query, name: "from", now, out DateTimeOffset? from) & TryParseTime(query,
            name: "to",
            now,
            out DateTimeOffset? to);

        historyQuery = hasValidTimes ? new HistoryQuery(from, to, Fields: [.. fields], query.ContainsKey(key: "flat")) : null;

        return hasValidTimes;
    }

    // A field is selected by its own path, or by the path of anything it is part of.
    public bool Selects(string path)
    {
        return Fields.IsEmpty
            || Fields.Any(field => path.StartsWith(field, StringComparison.Ordinal) && (path.Length == field.Length || path[field.Length] is '.' or '['));
    }

    private static bool TryParseTime(IQueryCollection query, string name, DateTimeOffset now, out DateTimeOffset? time)
    {
        time = null;

        if (!query.TryGetValue(name, out StringValues values))
            return true;

        if (!long.TryParse(values.ToString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long milliseconds))
            return false;

        if (milliseconds > MaximumUnixTimeMilliseconds)
            return false;

        time = milliseconds > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds)
            : DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(now.ToUnixTimeMilliseconds() + milliseconds, val2: 0));

        return true;
    }
}
