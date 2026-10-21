using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Services;

// Shared paging for the log lists (REQ-FUNC-5.8): 10 rows per page.
public static class LogPaging
{
    public const int PageSize = 10;

    // Takes an already filtered and ordered query, returns just one page.
    // The page numbers and the filter dates go to ViewData for the pager.
    public static async Task<List<T>> PageAsync<T>(
        IQueryable<T> query, ViewDataDictionary viewData, int page, DateOnly? from, DateOnly? to)
    {
        var total = await query.CountAsync();
        var pages = Math.Max(1, (int)Math.Ceiling(total / (double)PageSize));
        page = Math.Clamp(page, 1, pages);   // bad page numbers become the nearest valid page

        viewData["Page"] = page;
        viewData["Pages"] = pages;
        viewData["From"] = from;
        viewData["To"] = to;

        return await query.Skip((page - 1) * PageSize).Take(PageSize).ToListAsync();
    }
}