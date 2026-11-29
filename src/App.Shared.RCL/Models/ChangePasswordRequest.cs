using System.ComponentModel.DataAnnotations;

using Microsoft.Extensions.Validation;

namespace App.Shared.RCL.Models;

// MinLength(8) on a string reads Length, so the attribute's reflected Count path never runs.
#pragma warning disable IL2026
[ValidatableType]
public sealed record ChangePasswordRequest(
    [Required] string CurrentPassword,
    [Required, MinLength(8)] string NewPassword);
#pragma warning restore IL2026
