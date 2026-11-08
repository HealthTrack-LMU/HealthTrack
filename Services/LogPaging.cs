using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Services;

// Shared paging for the log lists (REQ-FUNC-5.8): 10 rows per page.
public static class LogPaging
{
    public const int PageSize = 10;

    // Takes an already filtered and ordered query, returns just one page.
    // The controller copies the page numbers and filter dates into ViewData for the pager.
    public static async Task<PagedResult<T>> PageAsync<T>(IQueryable<T> query, int page, DateOnly? from, DateOnly? to)
    {
        var total = await query.CountAsync();
        var pages = Math.Max(1, (int)Math.Ceiling(total / (double)PageSize));
        page = Math.Clamp(page, 1, pages);   // bad page numbers become the nearest valid page

        var items = await query.Skip((page - 1) * PageSize).Take(PageSize).ToListAsync();
        return new PagedResult<T>(items, page, pages, from, to);
    }
}
