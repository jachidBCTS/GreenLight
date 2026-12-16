namespace SchoolFlow.Web.Services;

/// <summary>
/// Queue #124: one page of a long list. <see cref="Total"/> is known for small lists ("Page 2 of 5");
/// otherwise only whether there is a next page. <see cref="Url"/> builds the link for a page number.
/// </summary>
public sealed record Pager(int Page, int PageSize, int? Total, bool HasMore, Func<int, string> Url, string Previous = "Previous", string Next = "Next")
{
    public int? Pages => Total is int t ? Math.Max(1, (t + PageSize - 1) / PageSize) : null;
    public bool HasPrevious => Page > 1;
    public bool HasNext => Pages is int p ? Page < p : HasMore;
    public bool Shown => HasPrevious || HasNext;

    /// <summary>A page number from the query string, kept at 1 or more (and at most the last page when the total is known).</summary>
    public static int Clamp(int page, int? total, int pageSize)
    {
        page = Math.Max(1, page);
        return total is int t ? Math.Min(page, Math.Max(1, (t + pageSize - 1) / pageSize)) : page;
    }
}
