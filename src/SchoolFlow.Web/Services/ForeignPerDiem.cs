using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SchoolFlow.Core.Forms;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>
/// The State Department's foreign per diem rates (queue #41): kept in <see cref="ForeignPerDiemRate"/>, replaced each
/// month by an admin's upload (Admin → Rates), cached in memory for the travel form's lookups and suggestions.
/// </summary>
public sealed class ForeignPerDiemStore
{
    private const string CacheKey = "foreign-perdiem";
    public const string UploadedSetting = "foreignPerDiem.uploaded";
    /// <summary>The State Department's publication date (yyyy-MM-dd) of the rates now loaded, when fetched from its website (queue #45).</summary>
    public const string PublishedSetting = "foreignPerDiem.published";
    private readonly AppDbContext _db;
    private readonly IMemoryCache _cache;

    public ForeignPerDiemStore(AppDbContext db, IMemoryCache cache)
    {
        _db = db;
        _cache = cache;
    }

    /// <summary>Every place, by the key of its label ("paris, france") and by country for "Other".</summary>
    public sealed class Table
    {
        public List<(string Label, ForeignPlace Place)> Places { get; } = new();
        public Dictionary<string, ForeignPlace> ByLabel { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, ForeignPlace> OtherByCountry { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> CountryNames { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Loaded => Places.Count > 0;

        /// <summary>A typed destination ("Paris, France", "France", "Lyon, France") → its rates, or null.</summary>
        public ForeignPlace? Find(string typed)
        {
            var key = PerDiemDirectory.PlaceKey(typed);
            if (key.Length == 0) return null;
            if (ByLabel.TryGetValue(key, out var exact)) return exact;
            var comma = key.LastIndexOf(',');
            var country = (comma < 0 ? key : key[(comma + 1)..]).Trim();
            if (!CountryNames.TryGetValue(country, out var name)) return null;
            var city = comma < 0 ? "" : key[..comma].Trim();
            // A city the State Department does not list separately: the country's "Other" rate.
            if (city.Length > 0)
            {
                var match = Places.FirstOrDefault(p => !p.Place.IsOther && string.Equals(p.Place.Country, name, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(PerDiemDirectory.PlaceKey(p.Place.Location), city, StringComparison.OrdinalIgnoreCase));
                if (match.Place is not null) return match.Place;
            }
            return OtherByCountry.TryGetValue(name, out var other) ? other : null;
        }
    }

    public async Task<Table> LoadAsync(CancellationToken ct = default)
    {
        if (_cache.TryGetValue(CacheKey, out Table? hit) && hit is not null) return hit;
        var rows = await _db.ForeignPerDiemRates.AsNoTracking().ToListAsync(ct);
        var table = new Table();
        foreach (var group in rows.GroupBy(r => (r.Country, r.Location)).OrderBy(g => g.Key.Country).ThenBy(g => g.Key.Location))
        {
            var isOther = IsOther(group.Key.Location);
            var country = Nice(group.Key.Country);
            var place = new ForeignPlace(country, isOther ? "" : Nice(group.Key.Location), isOther,
                group.Select(r => new ForeignSeason(r.SeasonStart, r.SeasonEnd, r.Lodging, r.Meals)).ToList(),
                group.Max(r => r.EffectiveDate));
            var label = isOther ? $"{country} (other places)" : $"{place.Location}, {country}";
            table.Places.Add((label, place));
            table.ByLabel[PerDiemDirectory.PlaceKey(label)] = place;
            table.CountryNames[PerDiemDirectory.PlaceKey(country)] = country;
            if (isOther) table.OtherByCountry[country] = place;
        }
        _cache.Set(CacheKey, table, TimeSpan.FromHours(1));
        return table;
    }

    /// <summary>Places matching what was typed, for the suggestion list under the destination box.</summary>
    public async Task<List<string>> SearchAsync(string query, CancellationToken ct)
    {
        var words = PerDiemDirectory.PlaceKey(query).Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return new();
        var table = await LoadAsync(ct);
        return table.Places
            .Where(p => words.All(w => p.Label.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(p => p.Place.Location.StartsWith(words[0], StringComparison.OrdinalIgnoreCase) || p.Place.Country.StartsWith(words[0], StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(p => p.Place.IsOther ? 1 : 0)
            .ThenBy(p => p.Label)
            .Take(8).Select(p => p.Label).ToList();
    }

    public void Invalidate() => _cache.Remove(CacheKey);

    /// <summary>
    /// Replaces the whole table with an uploaded or fetched file's rows, in one transaction. SQL Server's retrying
    /// connection only allows a transaction inside its execution strategy, so the whole replacement runs (and, after a
    /// dropped connection, re-runs from scratch) there.
    /// </summary>
    public async Task ReplaceAsync(IReadOnlyList<ForeignPerDiemRate> rows, string summary, string by, CancellationToken ct, DateTime? published = null)
    {
        var strategy = _db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            _db.ChangeTracker.Clear();
            foreach (var row in rows) row.Id = 0;
            await using var tx = await _db.Database.BeginTransactionAsync(ct);
            await _db.ForeignPerDiemRates.ExecuteDeleteAsync(ct);
            _db.ForeignPerDiemRates.AddRange(rows);
            await SetAsync(UploadedSetting, summary.Length > 2000 ? summary[..2000] : summary, by, ct);
            await SetAsync(PublishedSetting, published?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "", by, ct);
            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        });
        _db.ChangeTracker.Clear();
        Invalidate();
    }

    private async Task SetAsync(string key, string value, string by, CancellationToken ct)
    {
        var setting = await _db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (setting is null) _db.Settings.Add(setting = new AppSetting { Key = key });
        setting.Value = value;
        setting.UpdatedAt = DateTime.UtcNow;
        setting.UpdatedBy = by;
    }

    public static bool IsOther(string location) => location.Trim().Trim('[', ']', '(', ')').Trim().Equals("Other", StringComparison.OrdinalIgnoreCase);

    /// <summary>"FRANCE" → "France"; names already in mixed case are kept.</summary>
    public static string Nice(string text)
    {
        text = text.Trim();
        return text.Any(char.IsLower) ? text : CultureInfo.GetCultureInfo("en-US").TextInfo.ToTitleCase(text.ToLowerInvariant());
    }
}

/// <summary>
/// Reads the State Department's per diem table from an uploaded file: CSV, Excel (.xlsx), XML or the rates web page (.html). Columns are
/// found by their headings (country, post/location, season start and end, lodging, M&amp;IE, effective date), so
/// small changes to the file's layout do not matter.
/// </summary>
public static class ForeignPerDiemFile
{
    public sealed record Result(List<ForeignPerDiemRate> Rows, string? Error, int Skipped);

    public static Result Read(Stream stream, string fileName)
    {
        List<List<string>> table;
        try
        {
            var ext = Path.GetExtension(fileName).ToLowerInvariant();
            table = ext switch
            {
                ".xlsx" => ReadXlsx(stream),
                ".xml" => ReadXml(stream),
                ".csv" or ".txt" => ReadCsv(stream),
                ".html" or ".htm" => ReadHtml(stream),
                _ => throw new InvalidDataException("Upload the file as .xlsx (Excel), .csv, .xml or the saved web page (.html)."),
            };
        }
        catch (InvalidDataException ex) { return new(new(), ex.Message, 0); }
        catch (Exception ex) when (ex is XmlException or IOException) { return new(new(), "The file could not be read: " + ex.Message, 0); }
        return Parse(table);
    }

    /// <summary>
    /// Counts what was read and refuses a table that is clearly not the whole world (fewer than 20 countries),
    /// so a wrong file or a half-loaded page never replaces the rates in use.
    /// </summary>
    public static (int Countries, int Places, DateTime? Effective, string? Error) Check(Result read)
    {
        if (read.Error is not null) return (0, 0, null, read.Error);
        var countries = read.Rows.Select(r => r.Country.Trim().ToUpperInvariant()).Distinct().Count();
        var places = read.Rows.Select(r => (r.Country.Trim().ToUpperInvariant(), r.Location.Trim().ToUpperInvariant())).Distinct().Count();
        var effective = read.Rows.Max(r => r.EffectiveDate);
        return countries < 20
            ? (countries, places, effective, $"It has rates for only {countries} countr{(countries == 1 ? "y" : "ies")}, not the full list for all countries.")
            : (countries, places, effective, null);
    }

    private static string Norm(string header) => new(header.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Finds the heading row (within the first 100 rows: a web page has its menu first) and turns the rows under it into rates.</summary>
    public static Result Parse(List<List<string>> table)
    {
        for (var h = 0; h < Math.Min(100, table.Count); h++)
        {
            var heads = table[h].Select(Norm).ToList();
            int Find(Func<string, bool> test) => heads.FindIndex(x => x.Length > 0 && test(x));
            var country = Find(x => x.StartsWith("country") && !x.Contains("code"));
            var location = Find(x => x is "post" or "postname" or "city" or "locality" or "place" || x.StartsWith("location") && !x.Contains("code"));
            var start = Find(x => x.Contains("season") && (x.Contains("start") || x.Contains("begin") || x.Contains("from")));
            var end = Find(x => x.Contains("season") && (x.Contains("end") || x.Contains("thru") || x.Contains("through") || x.EndsWith("to")));
            var lodging = Find(x => x.Contains("lodging"));
            var mie = Find(x => x is "mie" or "mandie" || x.StartsWith("mierate") || x.Contains("meal") && x.Contains("incidental"));
            var meals = mie >= 0 ? -1 : Find(x => x.Contains("meal") && !x.Contains("proportional"));
            var incidentals = mie >= 0 ? -1 : Find(x => x.Contains("incidental"));
            var effective = Find(x => x.Contains("effective"));
            if (country < 0 || location < 0 || lodging < 0 || (mie < 0 && meals < 0)) continue;

            var rows = new List<ForeignPerDiemRate>();
            var skipped = 0;
            for (var r = h + 1; r < table.Count; r++)
            {
                var row = table[r];
                string Cell(int i) => i >= 0 && i < row.Count ? row[i].Trim() : "";
                if (row.All(string.IsNullOrWhiteSpace)) continue;
                var c = Cell(country);
                var l = Cell(location);
                var lodge = Money(Cell(lodging));
                var food = mie >= 0 ? Money(Cell(mie)) : Money(Cell(meals)) is decimal m ? m + (Money(Cell(incidentals)) ?? 0m) : null;
                if (c.Length == 0 || l.Length == 0 || lodge is null || food is null) { skipped++; continue; }
                rows.Add(new ForeignPerDiemRate
                {
                    Country = Cut(c, 100), Location = Cut(l, 150),
                    SeasonStart = MonthDay(Cell(start)) ?? 101, SeasonEnd = MonthDay(Cell(end)) ?? 1231,
                    Lodging = lodge.Value, Meals = food.Value, EffectiveDate = Date(Cell(effective)),
                });
            }
            if (rows.Count == 0) return new(rows, "The headings were found, but no rows of rates under them.", skipped);
            return new(rows, null, skipped);
        }
        return new(new(), "This does not look like the per diem table: no heading row with Country, Post (or Location), Lodging and M&IE columns was found.", 0);
    }

    private static string Cut(string s, int max) => s.Length > max ? s[..max] : s;

    private static decimal? Money(string text)
    {
        text = text.Replace("$", "").Replace(",", "").Trim();
        return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && d >= 0 && d < 100_000 ? d : null;
    }

    /// <summary>"01/15", "1/15", "01-15", "01/15/2026", an ISO date or an Excel date number → 115 (MMDD).</summary>
    private static int? MonthDay(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (Date(text) is DateTime d) return d.Month * 100 + d.Day;
        var parts = text.Split('/', '-', '.');
        if (parts.Length >= 2 && int.TryParse(parts[0], out var m) && int.TryParse(parts[1], out var day) && m is >= 1 and <= 12 && day is >= 1 and <= 31)
            return m * 100 + day;
        return null;
    }

    private static DateTime? Date(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial))
            return serial is > 20000 and < 80000 ? DateTime.FromOADate(serial).Date : null;
        string[] formats = { "M/d/yyyy", "MM/dd/yyyy", "yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss", "M/d/yyyy h:mm:ss tt", "d-MMM-yyyy", "dd-MMM-yy", "MMMM d, yyyy" };
        return DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.Date : null;
    }

    // ---- File formats ----------------------------------------------------------------------------

    public static List<List<string>> ReadCsv(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        var firstLine = text.Split('\n')[0];
        var delimiter = firstLine.Count(ch => ch == '\t') > firstLine.Count(ch => ch == ',') ? '\t' : ',';
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (ch == '"') quoted = false;
                else cell.Append(ch);
            }
            else if (ch == '"') quoted = true;
            else if (ch == delimiter) { row.Add(cell.ToString()); cell.Clear(); }
            else if (ch == '\n') { row.Add(cell.ToString()); cell.Clear(); rows.Add(row); row = new(); }
            else if (ch != '\r') cell.Append(ch);
        }
        if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add(row); }
        return rows;
    }

    /// <summary>
    /// A web page's table rows (queue #45): the State Department's "All Locations" rates page, fetched or saved as .html.
    /// Rows with fewer than three cells (menus, layout tables) are left out; tags are removed and entities decoded.
    /// </summary>
    public static List<List<string>> ReadHtml(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return ParseHtml(reader.ReadToEnd());
    }

    private static readonly System.Text.RegularExpressions.Regex HtmlTag = new(
        @"<(/?)(tr|td|th|script|style)\b[^>]*>|<[^>]*>",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public static List<List<string>> ParseHtml(string html)
    {
        var rows = new List<List<string>>();
        List<string>? row = null;
        StringBuilder? cell = null;
        void EndCell() { if (row is not null && cell is not null) row.Add(Clean(cell.ToString())); cell = null; }
        void EndRow() { EndCell(); if (row is not null && row.Count >= 3) rows.Add(row); row = null; }
        var at = 0;
        foreach (System.Text.RegularExpressions.Match m in HtmlTag.Matches(html))
        {
            if (m.Index < at) continue;
            cell?.Append(html, at, m.Index - at);
            at = m.Index + m.Length;
            if (!m.Groups[2].Success) { cell?.Append(' '); continue; }
            var name = m.Groups[2].Value.ToLowerInvariant();
            var closing = m.Groups[1].Value == "/";
            if (name is "script" or "style")
            {
                if (closing) continue;
                var end = html.IndexOf("</" + name, at, StringComparison.OrdinalIgnoreCase);
                at = end < 0 ? html.Length : end;
                continue;
            }
            if (name == "tr") { EndRow(); if (!closing) row = new(); }
            else if (closing) EndCell();
            else { EndCell(); row ??= new(); cell = new(); }
        }
        cell?.Append(html, at, html.Length - at);
        EndRow();
        return rows;
    }

    private static string Clean(string text) =>
        System.Text.RegularExpressions.Regex.Replace(System.Net.WebUtility.HtmlDecode(text), @"\s+", " ").Trim();

    private static XDocument LoadXml(Stream stream) =>
        XDocument.Load(XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }));

    /// <summary>The first worksheet of an Excel file, as text (shared and inline strings, numbers as written).</summary>
    public static List<List<string>> ReadXlsx(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var strings = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") is { } shared)
        {
            using var s = shared.Open();
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            strings.AddRange(LoadXml(s).Root!.Elements(ns + "si").Select(si => string.Concat(si.Descendants(ns + "t").Select(t => t.Value))));
        }
        var sheet = zip.GetEntry("xl/worksheets/sheet1.xml")
            ?? zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal) && e.FullName.EndsWith(".xml", StringComparison.Ordinal)).OrderBy(e => e.FullName).FirstOrDefault()
            ?? throw new InvalidDataException("The Excel file has no worksheet.");
        using var sheetStream = sheet.Open();
        var doc = LoadXml(sheetStream);
        XNamespace m = doc.Root!.Name.Namespace;
        var rows = new List<List<string>>();
        foreach (var r in doc.Descendants(m + "row"))
        {
            var row = new List<string>();
            foreach (var c in r.Elements(m + "c"))
            {
                var col = ColumnIndex((string?)c.Attribute("r"), row.Count);
                while (row.Count < col) row.Add("");
                var type = (string?)c.Attribute("t");
                var value = c.Element(m + "v")?.Value ?? "";
                row.Add(type switch
                {
                    "s" => int.TryParse(value, out var i) && i >= 0 && i < strings.Count ? strings[i] : "",
                    "inlineStr" => string.Concat(c.Descendants(m + "t").Select(t => t.Value)),
                    _ => value,
                });
            }
            rows.Add(row);
        }
        return rows;
    }

    private static int ColumnIndex(string? reference, int fallback)
    {
        if (string.IsNullOrEmpty(reference)) return fallback;
        var n = 0;
        foreach (var ch in reference.TakeWhile(char.IsLetter)) n = n * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        return n > 0 ? n - 1 : fallback;
    }

    /// <summary>An XML file: the most common element whose children are all plain values is one row; its children's names are the headings.</summary>
    public static List<List<string>> ReadXml(Stream stream)
    {
        var doc = LoadXml(stream);
        var records = doc.Descendants()
            .Where(e => e.Elements().Count() >= 3 && e.Elements().All(c => !c.HasElements))
            .GroupBy(e => e.Name).OrderByDescending(g => g.Count()).FirstOrDefault()?.ToList()
            ?? throw new InvalidDataException("No rows of rates were found in the XML file.");
        var headings = records.SelectMany(r => r.Elements().Select(c => c.Name.LocalName)).Distinct().ToList();
        var rows = new List<List<string>> { headings };
        foreach (var record in records)
            rows.Add(headings.Select(h => record.Elements().FirstOrDefault(c => c.Name.LocalName == h)?.Value ?? "").ToList());
        return rows;
    }
}
