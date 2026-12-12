using System.ComponentModel.DataAnnotations;

namespace yt.Services;

[AttributeUsage(AttributeTargets.Property)]
public class NotInFutureAttribute : ValidationAttribute
{
    public override bool IsValid(object? value) =>
        value is null || (value is DateOnly d && d <= DateOnly.FromDateTime(DateTime.Today));
}
