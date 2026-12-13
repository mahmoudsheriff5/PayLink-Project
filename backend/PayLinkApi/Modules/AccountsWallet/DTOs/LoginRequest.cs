using System.ComponentModel.DataAnnotations;

namespace PayLinkApi.Modules.AccountsWallet.DTOs;

// Defines and validates the email and password required for login.
public class LoginRequest
{
    [Required]
    [EmailAddress]
    [StringLength(255)]
    public string Email { get; set; } = string.Empty;

    [Required]
    [StringLength(100)]
    public string Password { get; set; } = string.Empty;
}