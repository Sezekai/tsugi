namespace Tsugi.Core;

/// <summary>
/// Zerochan's API gives no dates, but its post numbers rise steadily over time, so a post's date is worked out from the dates of
/// nearby numbers (read from Zerochan's pages in December 2026, plus any Tsugi learns later from posts it opens). Good to within a
/// few days, which is enough to blend Zerochan into a newest-first feed. Such dates are marked as estimates.
/// </summary>
public static class ZerochanDates
{
    private static readonly (long id, DateTime when)[] Built = new (long, string)[]
    {
        (1, "2007-10-01T00:00:00"),
        (300000, "2010-10-02T17:12:22"), (400000, "2011-01-08T21:16:06"), (500000, "2011-03-31T14:47:01"), (600007, "2011-06-05T07:08:44"),
        (700000, "2011-08-02T22:42:57"), (800000, "2011-10-05T08:21:57"), (900000, "2011-12-13T08:26:59"), (1000000, "2012-02-21T00:24:26"),
        (1100000, "2012-05-03T01:26:06"), (1200000, "2012-07-22T05:37:14"), (1300014, "2012-10-14T20:20:09"), (1400000, "2013-01-14T09:24:59"),
        (1500000, "2013-05-17T18:55:05"), (1650000, "2013-12-29T19:21:02"), (1800000, "2014-11-14T20:14:19"), (1950000, "2015-12-14T06:07:46"),
        (2100000, "2017-06-01T08:49:17"), (2250000, "2018-01-15T18:24:36"), (2400000, "2018-09-30T19:56:51"), (2550000, "2019-04-19T23:01:07"),
        (2700000, "2019-09-17T16:04:44"), (2850000, "2020-02-10T05:01:39"), (3000000, "2020-07-06T09:49:05"), (3150000, "2020-12-07T21:48:12"),
        (3300000, "2021-04-20T10:53:13"), (3450000, "2021-09-19T15:22:32"), (3600000, "2022-03-18T14:02:38"), (3750000, "2022-09-07T15:00:39"),
        (3900000, "2023-02-20T15:00:30"), (4050000, "2023-11-03T23:00:45"), (4200000, "2024-06-14T12:59:45"), (4350007, "2024-11-29T19:43:02"),
        (4500000, "2025-05-24T22:24:34"), (4600000, "2025-10-10T02:05:34"), (4746857, "2026-12-26T09:01:54"),
    }.Select(a => (a.Item1, DateTime.SpecifyKind(DateTime.Parse(a.Item2, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc))).ToArray();

    private static readonly object Lock = new();
    private static List<(long id, DateTime when)> _anchors = Built.ToList();

    /// <summary>Adds dates Tsugi has read from Zerochan's pages (kept in the database), so estimates get better over time.</summary>
    public static void Learn(IEnumerable<(long id, DateTime when)> known)
    {
        lock (Lock)
        {
            var all = Built.Concat(known).GroupBy(a => a.id).Select(g => g.First()).OrderBy(a => a.id).ToList();
            // keep them in step: a learned date that runs backwards is dropped
            var clean = new List<(long, DateTime)>();
            foreach (var a in all) if (clean.Count == 0 || a.when >= clean[^1].Item2) clean.Add(a);
            _anchors = clean;
        }
    }

    public static DateTime Estimate(long id)
    {
        List<(long id, DateTime when)> a;
        lock (Lock) a = _anchors;
        if (id <= a[0].id) return a[0].when;
        for (int i = 1; i < a.Count; i++)
        {
            if (id > a[i].id) continue;
            var (i0, t0) = a[i - 1]; var (i1, t1) = a[i];
            double f = (id - i0) / (double)Math.Max(1, i1 - i0);
            return t0.AddTicks((long)((t1 - t0).Ticks * f));
        }
        // past the last known number: carry on at the recent rate
        var (pi, pt) = a[^2]; var (li, lt) = a[^1];
        double perId = (lt - pt).Ticks / (double)Math.Max(1, li - pi);
        var est = lt.AddTicks((long)(perId * (id - li)));
        return est > DateTime.UtcNow ? DateTime.UtcNow : est;
    }
}
