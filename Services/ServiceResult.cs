namespace HealthTrack.Services;

// What happened when a service was asked to save or change something.
public enum ServiceOutcome
{
    Ok,         // saved
    Forbidden,  // not this user's record, or it no longer exists (both look the same)
    Invalid,    // a rule on one form field failed (see Field and Message)
    Failed      // the database refused; nothing was kept (see Message)
}

// Small result for expected failures, so services return instead of throwing.
// Message is always friendly text (no SQL, no exception text). Id is the saved record's id, when there is one.
public sealed record ServiceResult(ServiceOutcome Outcome, string? Message = null, int? Id = null, string? Field = null)
{
    public bool Succeeded => Outcome == ServiceOutcome.Ok;

    public static ServiceResult Ok(int? id = null) => new(ServiceOutcome.Ok, Id: id);

    public static ServiceResult Forbidden() => new(ServiceOutcome.Forbidden);

    public static ServiceResult Invalid(string field, string message) => new(ServiceOutcome.Invalid, message, Field: field);

    public static ServiceResult Failed(string message) => new(ServiceOutcome.Failed, message);
}

// One page of a list plus what the pager needs (REQ-FUNC-5.8). From and To are the active date filter.
public sealed record PagedResult<T>(List<T> Items, int Page, int Pages, DateOnly? From, DateOnly? To);
