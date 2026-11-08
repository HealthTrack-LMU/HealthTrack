using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.ViewModels;

/// <summary>One table row of the Administrator user list: account details only, never health data (BR-08, REQ-FUNC-4.2).</summary>
public sealed record AdminUserRow(
    string Id,
    string FullName,
    string Email,
    string Role,
    bool IsActive,
    string? Specialty,
    string? TrainerName,
    DateTime? LastLoginAt,
    int AssignedClientCount);

/// <summary>An active Trainer offered in the assign dropdown.</summary>
public sealed record TrainerOption(string Id, string FullName);

/// <summary>Everything the /Admin/Users page shows: the filtered page, the filters, the pager and the unassigned-clients panel.</summary>
public sealed class AdminUserListViewModel
{
    public IReadOnlyList<AdminUserRow> Items { get; init; } = [];
    public int Page { get; init; } = 1;
    public int Pages { get; init; } = 1;
    public int Total { get; init; }

    // The filters as the user typed them (valid role and status only), kept in the pager and action links.
    public string? Search { get; init; }
    public string? Role { get; init; }
    public string? Status { get; init; }

    public IReadOnlyList<AdminUserRow> UnassignedClients { get; init; } = [];
    public int UnassignedTotal { get; init; }
    public IReadOnlyList<TrainerOption> Trainers { get; init; } = [];

    // The signed-in Administrator: their own Deactivate button is disabled.
    public string CurrentUserId { get; init; } = string.Empty;
}

/// <summary>Posted by Deactivate, Reactivate and Unassign: only the list filters, so the redirect returns to the same view.</summary>
public class AdminUserActionViewModel
{
    [StringLength(100)]
    public string? Search { get; set; }

    [StringLength(20)]
    public string? RoleFilter { get; set; }

    [StringLength(20)]
    public string? StatusFilter { get; set; }

    public int Page { get; set; } = 1;
}

/// <summary>Posted by Assign: the chosen Trainer (form field "trainerId") plus the list filters.</summary>
public sealed class AssignTrainerViewModel : AdminUserActionViewModel
{
    [ModelBinder(Name = "trainerId")]
    [Required(ErrorMessage = "Choose a trainer.")]
    [StringLength(450)]
    public string? SelectedTrainerId { get; set; }
}
