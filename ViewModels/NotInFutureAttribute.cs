using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace HealthTrack.ViewModels;

/// <summary>Rejects a date after today (REQ-FUNC-1.1 date of birth); null passes so [Required] reports it. Client side via validators.js.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class NotInFutureAttribute : ValidationAttribute, IClientModelValidator
{
    public NotInFutureAttribute() : base("Date of birth cannot be in the future.")
    {
    }

    public override bool IsValid(object? value) => value switch
    {
        DateOnly d => d <= DateOnly.FromDateTime(DateTime.Today),
        DateTime dt => dt.Date <= DateTime.Today,
        _ => true
    };

    public void AddValidation(ClientModelValidationContext context)
    {
        context.Attributes["data-val"] = "true";
        context.Attributes["data-val-notinfuture"] = FormatErrorMessage(context.ModelMetadata.GetDisplayName());
    }
}
